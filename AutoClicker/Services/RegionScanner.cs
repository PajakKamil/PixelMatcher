using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using AutoClicker.Resources;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace AutoClicker.Services;

/// <summary>
/// Scans a rectangular screen region for a pixel matching (within tolerance) the
/// given color.
///
/// Performance:
/// - screen capture goes through DXGI Desktop Duplication - the desktop frame lives
///   on the GPU, avoiding the costly full DWM-composition copy into RAM on every call
///   (which is what the earlier GDI BitBlt was doing);
/// - <c>AcquireNextFrame</c> with a zero timeout returns immediately: if the desktop
///   has not changed, the previous copy is reused instead of waiting for a new frame;
/// - only a small region around the cursor is copied on the GPU into a small staging
///   texture that is readable by the CPU;
/// - the region is copied into a contiguous buffer and scanned with a SIMD path (AVX2,
///   8 pixels per iteration) with a scalar fallback.
///
/// The instance is not thread-safe - it must be used from a single thread.
/// </summary>
public sealed unsafe class RegionScanner : IDisposable
{
    private const int BitsPerByte = 8;
    private const int AlphaMask = 0x00FFFFFF; // BGRA pixel without the alpha channel
    private const int MaxChannelValue = 255;
    private const int Avx2PixelStride = 8; // pixels per single Vector256 iteration
    private const int BytesPerPixel = 4;

    // AcquireNextFrame: 0 ms => immediate return when no new frame is available (cache).
    private const uint AcquireTimeoutImmediateMs = 0;
    // First frame: wait briefly so the desktop copy does not stay empty.
    private const uint AcquireTimeoutFirstFrameMs = 200;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGIAdapter _adapter;

    // Duplication targets a single monitor - the one the cursor is currently on.
    private IDXGIOutputDuplication? _duplication;
    private int _outputLeft;
    private int _outputTop;
    private int _outputRight;
    private int _outputBottom;

    // Full copy of the desktop from the latest frame (GPU texture).
    private ID3D11Texture2D? _desktopCopy;
    private int _desktopWidth;
    private int _desktopHeight;
    private Format _desktopFormat;

    private ID3D11Texture2D? _staging; // small region around the cursor, CPU-readable
    private uint* _bits;               // contiguous pixel buffer for the SIMD scan
    private int _width;
    private int _height;

    public RegionScanner()
    {
        Result hr = D3D11.D3D11CreateDevice(
            null, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
            null, out ID3D11Device? device);

        if (hr.Failure || device is null)
        {
            throw new InvalidOperationException(
                string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    Strings.ErrorDirect3DDeviceCreation, hr.Code));
        }

        _device = device;
        _context = _device.ImmediateContext;

        using IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        _adapter = dxgiDevice.GetAdapter();
    }

    /// <summary>
    /// Copies the area [centerX +/- halfWidth, centerY +/- halfHeight] from the screen and
    /// checks whether it contains a pixel matching <paramref name="target"/> within
    /// <paramref name="tolerance"/> on each of the R, G, B channels.
    /// </summary>
    public bool ContainsMatch(int centerX, int centerY, int halfWidth, int halfHeight,
        Pixel target, int tolerance)
    {
        int width = halfWidth * 2 + 1;
        int height = halfHeight * 2 + 1;

        bool ready;
#if DEBUG
        using (PerfLogger.Step("EnsureDuplication"))
#endif
        {
            ready = EnsureDuplication(centerX, centerY);
        }

        if (!ready)
        {
            return false; // cursor outside all monitors or duplication temporarily unavailable
        }

        bool haveFrame;
#if DEBUG
        using (PerfLogger.Step("AcquireFrame"))
#endif
        {
            haveFrame = RefreshDesktopCopy();
        }

        if (!haveFrame)
        {
            return false;
        }

        EnsureBuffers(width, height);

        // Region in monitor-local coordinates; clamp it to the screen edges, since a
        // cursor near the edge would produce a region extending beyond the desktop.
        int localX = centerX - _outputLeft;
        int localY = centerY - _outputTop;
        int left = Math.Clamp(localX - halfWidth, 0, _desktopWidth);
        int top = Math.Clamp(localY - halfHeight, 0, _desktopHeight);
        int right = Math.Clamp(localX + halfWidth + 1, 0, _desktopWidth);
        int bottom = Math.Clamp(localY + halfHeight + 1, 0, _desktopHeight);

        int copyWidth = right - left;
        int copyHeight = bottom - top;
        if (copyWidth <= 0 || copyHeight <= 0)
        {
            return false;
        }

#if DEBUG
        using (PerfLogger.Step("CopyRegion"))
#endif
        {
            // The GPU copies only a small slice of the desktop copy into the staging texture.
            _context.CopySubresourceRegion(_staging!, 0, 0, 0, 0, _desktopCopy!, 0,
                new Box(left, top, 0, right, bottom, 1));
        }

        int pixelCount = copyWidth * copyHeight;

#if DEBUG
        using (PerfLogger.Step("MapCopy"))
#endif
        {
            CopyStagingToBuffer(copyWidth, copyHeight);
        }

        // Tolerance >= 255 means any pixel matches; clamp to the channel range.
        tolerance = Math.Clamp(tolerance, 0, MaxChannelValue);

        bool found;
#if DEBUG
        using (PerfLogger.Step("Scan"))
#endif
        {
            found = Avx2.IsSupported
                ? ScanAvx2(pixelCount, target, tolerance)
                : ScanScalar(pixelCount, target, tolerance);
        }

        return found;
    }

    /// <summary>
    /// Ensures the duplication targets the monitor where the cursor currently is. When
    /// the cursor moved to a different monitor (or no duplication exists yet), it is
    /// recreated. Returns false when the cursor is outside all monitors.
    /// </summary>
    private bool EnsureDuplication(int x, int y)
    {
        if (_duplication != null && ContainsPoint(x, y))
        {
            return true;
        }

        DisposeDuplication();

        for (uint i = 0; ; i++)
        {
            Result hr = _adapter.EnumOutputs(i, out IDXGIOutput? output);
            if (hr.Failure || output is null)
            {
                break; // end of the monitor list
            }

            using (output)
            {
                var bounds = output.Description.DesktopCoordinates;
                if (x < bounds.Left || x >= bounds.Right || y < bounds.Top || y >= bounds.Bottom)
                {
                    continue;
                }

                try
                {
                    using IDXGIOutput1 output1 = output.QueryInterface<IDXGIOutput1>();
                    _duplication = output1.DuplicateOutput(_device);
                }
                catch (SharpGenException)
                {
                    // Duplication can fail (e.g. another process already duplicates this monitor).
                    return false;
                }

                _outputLeft = bounds.Left;
                _outputTop = bounds.Top;
                _outputRight = bounds.Right;
                _outputBottom = bounds.Bottom;
                return true;
            }
        }

        return false;
    }

    private bool ContainsPoint(int x, int y)
        => x >= _outputLeft && x < _outputRight && y >= _outputTop && y < _outputBottom;

    /// <summary>
    /// Fetches the latest desktop frame into <see cref="_desktopCopy"/>. When the desktop
    /// has not changed (timeout), the previous copy is kept. Returns false when no copy exists.
    /// </summary>
    private bool RefreshDesktopCopy()
    {
        uint timeout = _desktopCopy == null ? AcquireTimeoutFirstFrameMs : AcquireTimeoutImmediateMs;

        Result hr = _duplication!.AcquireNextFrame(timeout, out _, out IDXGIResource? resource);

        if (hr == Vortice.DXGI.ResultCode.WaitTimeout)
        {
            // Desktop unchanged - use the previous copy (if any).
            return _desktopCopy != null;
        }

        if (hr.Failure || resource is null)
        {
            // Most often AccessLost (resolution change, fullscreen) - recreate the duplication.
            DisposeDuplication();
            return false;
        }

        try
        {
            using ID3D11Texture2D frame = resource.QueryInterface<ID3D11Texture2D>();
            EnsureDesktopCopy(frame.Description);
            _context.CopyResource(_desktopCopy!, frame);
        }
        finally
        {
            resource.Dispose();
            _duplication!.ReleaseFrame();
        }

        return true;
    }

    /// <summary>(Re)creates the desktop-copy texture when the screen size or format changed.</summary>
    private void EnsureDesktopCopy(Texture2DDescription frameDesc)
    {
        if (_desktopCopy != null
            && _desktopWidth == frameDesc.Width
            && _desktopHeight == frameDesc.Height
            && _desktopFormat == frameDesc.Format)
        {
            return;
        }

        _desktopCopy?.Dispose();

        _desktopCopy = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = frameDesc.Width,
            Height = frameDesc.Height,
            MipLevels = 1,
            ArraySize = 1,
            Format = frameDesc.Format,
            SampleDescription = SampleDescription.Default,
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None
        });

        _desktopWidth = (int)frameDesc.Width;
        _desktopHeight = (int)frameDesc.Height;
        _desktopFormat = frameDesc.Format;
    }

    /// <summary>
    /// (Re)creates the staging texture and contiguous pixel buffer only when the size
    /// of the scanned region has changed.
    /// </summary>
    private void EnsureBuffers(int width, int height)
    {
        if (width == _width && height == _height && _staging != null && _bits != null)
        {
            return;
        }

        _staging?.Dispose();
        if (_bits != null)
        {
            NativeMemory.Free(_bits);
        }

        _staging = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width,
            Height = (uint)height,
            MipLevels = 1,
            ArraySize = 1,
            Format = _desktopFormat,
            SampleDescription = SampleDescription.Default,
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None
        });

        _bits = (uint*)NativeMemory.Alloc((nuint)(width * height) * sizeof(uint));
        _width = width;
        _height = height;
    }

    /// <summary>
    /// Maps the staging texture and copies the region row by row into the contiguous buffer.
    /// The staging RowPitch may be aligned (larger than the region width) - copying row by
    /// row produces a contiguous buffer that the SIMD scan can sweep in one pass.
    /// </summary>
    private void CopyStagingToBuffer(int copyWidth, int copyHeight)
    {
        MappedSubresource map = _context.Map(_staging!, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            byte* src = (byte*)map.DataPointer;
            int rowBytes = copyWidth * BytesPerPixel;

            for (int row = 0; row < copyHeight; row++)
            {
                Buffer.MemoryCopy(
                    src + (long)row * map.RowPitch,
                    _bits + (long)row * copyWidth,
                    rowBytes,
                    rowBytes);
            }
        }
        finally
        {
            _context.Unmap(_staging!, 0);
        }
    }

    /// <summary>
    /// SIMD path: compares 8 pixels at a time. Absolute difference is computed via
    /// saturating subtraction (|a-b| = sat(a-b) | sat(b-a)); a channel is within
    /// tolerance when the saturating subtraction by tolerance yields 0.
    /// </summary>
    private bool ScanAvx2(int pixelCount, Pixel target, int tolerance)
    {
        uint targetPixel = (uint)target.B
                         | ((uint)target.G << BitsPerByte)
                         | ((uint)target.R << (BitsPerByte * 2));

        Vector256<byte> targetVec = Vector256.Create(targetPixel).AsByte();
        Vector256<byte> toleranceVec = Vector256.Create((byte)tolerance);
        Vector256<uint> alphaMaskVec = Vector256.Create((uint)AlphaMask);
        Vector256<uint> zeroVec = Vector256<uint>.Zero;

        int vectorized = pixelCount - pixelCount % Avx2PixelStride;
        int i = 0;

        for (; i < vectorized; i += Avx2PixelStride)
        {
            Vector256<byte> pixels = Avx.LoadVector256((byte*)(_bits + i));

            Vector256<byte> absDiff = Avx2.Or(
                Avx2.SubtractSaturate(pixels, targetVec),
                Avx2.SubtractSaturate(targetVec, pixels));

            // Zero out the alpha channel of each pixel - it is not considered.
            Vector256<uint> masked = Avx2.And(absDiff.AsUInt32(), alphaMaskVec);

            // Channel within tolerance <=> byte == 0 after saturating subtraction of tolerance.
            Vector256<byte> within = Avx2.SubtractSaturate(masked.AsByte(), toleranceVec);

            // Pixel matches <=> all 4 bytes == 0 <=> the whole uint == 0.
            Vector256<uint> matched = Avx2.CompareEqual(within.AsUInt32(), zeroVec);

            if (Avx2.MoveMask(matched.AsByte()) != 0)
            {
                return true;
            }
        }

        // Tail: fewer than 8 pixels that did not fit into a vector.
        return ScanScalarFrom(i, pixelCount, target, tolerance);
    }

    private bool ScanScalar(int pixelCount, Pixel target, int tolerance)
        => ScanScalarFrom(0, pixelCount, target, tolerance);

    /// <summary>
    /// Branchless tolerance test: a difference is within [-tol, tol]
    /// <=> (uint)(diff + tol) &lt;= 2*tol (negative overflow wraps to a large number).
    /// </summary>
    private bool ScanScalarFrom(int start, int pixelCount, Pixel target, int tolerance)
    {
        uint span = (uint)(tolerance << 1);

        for (int i = start; i < pixelCount; i++)
        {
            uint c = _bits[i];
            int b = (int)(c & 0xFF);
            int g = (int)((c >> BitsPerByte) & 0xFF);
            int r = (int)((c >> (BitsPerByte * 2)) & 0xFF);

            if (((uint)(b - target.B + tolerance) <= span)
              & ((uint)(g - target.G + tolerance) <= span)
              & ((uint)(r - target.R + tolerance) <= span))
            {
                return true;
            }
        }

        return false;
    }

    private void DisposeDuplication()
    {
        _desktopCopy?.Dispose();
        _desktopCopy = null;
        _desktopWidth = 0;
        _desktopHeight = 0;

        _duplication?.Dispose();
        _duplication = null;

        _outputLeft = 0;
        _outputTop = 0;
        _outputRight = 0;
        _outputBottom = 0;

        // The desktop format can differ between monitors - force the staging to be recreated.
        _width = 0;
        _height = 0;
    }

    public void Dispose()
    {
        DisposeDuplication();

        _staging?.Dispose();
        if (_bits != null)
        {
            NativeMemory.Free(_bits);
            _bits = null;
        }

        _adapter.Dispose();
        _context.Dispose();
        _device.Dispose();
    }
}
