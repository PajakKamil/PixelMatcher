using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace AutoClicker.Services;

/// <summary>
/// Skanuje prostokatny obszar ekranu w poszukiwaniu pixela zgodnego (w tolerancji)
/// z zadanym kolorem.
///
/// Wydajnosc:
/// - przechwytywanie ekranu idzie przez DXGI Desktop Duplication - klatka pulpitu
///   zyje po stronie GPU, bez kosztownego zrzutu calej kompozycji DWM do RAM przy
///   kazdym wywolaniu (tym wlasnie bylo wczesniejsze GDI BitBlt);
/// - <c>AcquireNextFrame</c> z zerowym timeoutem zwraca natychmiast: gdy pulpit sie
///   nie zmienil, ponownie uzywamy poprzedniej kopii zamiast czekac na nowa klatke;
/// - z kopii pulpitu kopiowany jest na GPU jedynie maly obszar wokol kursora, po czym
///   trafia on do malej tekstury staging czytelnej dla CPU;
/// - obszar przepisywany jest do ciaglego bufora i skanowany sciezka SIMD (AVX2,
///   8 pixeli na iteracje) z fallbackiem skalarnym.
///
/// Instancja nie jest bezpieczna watkowo - powinna byc uzywana z jednego watku.
/// </summary>
public sealed unsafe class RegionScanner : IDisposable
{
    private const int BitsPerByte = 8;
    private const int AlphaMask = 0x00FFFFFF; // pixel BGRA bez kanalu alfa
    private const int MaxChannelValue = 255;
    private const int Avx2PixelStride = 8; // pixeli na jedna iteracje Vector256
    private const int BytesPerPixel = 4;

    // AcquireNextFrame: 0 ms => natychmiastowy zwrot, gdy nie ma nowej klatki (cache).
    private const uint AcquireTimeoutImmediateMs = 0;
    // Pierwsza klatka: czekamy chwile, zeby kopia pulpitu nie pozostala pusta.
    private const uint AcquireTimeoutFirstFrameMs = 200;

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGIAdapter _adapter;

    // Duplikacja dotyczy jednego monitora - tego, na ktorym aktualnie jest kursor.
    private IDXGIOutputDuplication? _duplication;
    private int _outputLeft;
    private int _outputTop;
    private int _outputRight;
    private int _outputBottom;

    // Pelna kopia pulpitu z ostatniej klatki (tekstura GPU).
    private ID3D11Texture2D? _desktopCopy;
    private int _desktopWidth;
    private int _desktopHeight;
    private Format _desktopFormat;

    private ID3D11Texture2D? _staging; // maly obszar wokol kursora, czytelny dla CPU
    private uint* _bits;               // ciagly bufor pixeli pod skan SIMD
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
                $"Nie udalo sie utworzyc urzadzenia Direct3D11 (hr=0x{hr.Code:X8}).");
        }

        _device = device;
        _context = _device.ImmediateContext;

        using IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>();
        _adapter = dxgiDevice.GetAdapter();
    }

    /// <summary>
    /// Kopiuje obszar [centerX +/- halfWidth, centerY +/- halfHeight] z ekranu i sprawdza,
    /// czy zawiera pixel zgodny z <paramref name="target"/> w granicach <paramref name="tolerance"/>
    /// na kazdym z kanalow R, G, B.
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
            return false; // kursor poza monitorami albo duplikacja chwilowo niedostepna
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

        // Obszar w ukladzie wspolrzednych monitora; przycinamy go do krawedzi ekranu,
        // bo kursor blisko brzegu daje obszar wystajacy poza pulpit.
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
            // GPU kopiuje tylko maly wycinek kopii pulpitu do tekstury staging.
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

        // Tolerancja >= 255 oznacza, ze dowolny pixel pasuje; ograniczamy do zakresu kanalu.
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
    /// Upewnia sie, ze duplikacja dotyczy monitora, na ktorym jest kursor. Gdy kursor
    /// przeszedl na inny monitor (lub duplikacji jeszcze nie ma), tworzy ja od nowa.
    /// Zwraca false, gdy kursor jest poza wszystkimi monitorami.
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
                break; // koniec listy monitorow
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
                    // Duplikacja moze sie nie udac (np. inny proces juz duplikuje ten monitor).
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
    /// Pobiera najnowsza klatke pulpitu do <see cref="_desktopCopy"/>. Gdy pulpit sie
    /// nie zmienil (timeout), zostaje poprzednia kopia. Zwraca false, gdy kopii nie ma.
    /// </summary>
    private bool RefreshDesktopCopy()
    {
        uint timeout = _desktopCopy == null ? AcquireTimeoutFirstFrameMs : AcquireTimeoutImmediateMs;

        Result hr = _duplication!.AcquireNextFrame(timeout, out _, out IDXGIResource? resource);

        if (hr == Vortice.DXGI.ResultCode.WaitTimeout)
        {
            // Pulpit bez zmian - korzystamy z poprzedniej kopii (o ile jest).
            return _desktopCopy != null;
        }

        if (hr.Failure || resource is null)
        {
            // Najczesciej AccessLost (zmiana rozdzielczosci, pelny ekran) - odtworzymy duplikacje.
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

    /// <summary>(Re)tworzy teksture kopii pulpitu, gdy zmienil sie rozmiar lub format ekranu.</summary>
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
    /// (Re)tworzy teksture staging i ciagly bufor pixeli tylko wtedy, gdy zmienil sie
    /// rozmiar skanowanego obszaru.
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
    /// Mapuje teksture staging i przepisuje obszar wiersz po wierszu do ciaglego bufora.
    /// RowPitch staging bywa wyrownany (wiekszy niz szerokosc obszaru) - kopia wierszami
    /// daje ciagly bufor, po ktorym skan SIMD idzie jednym przebiegiem.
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
    /// Sciezka SIMD: porownuje po 8 pixeli naraz. Roznica bezwzgledna liczona jest przez
    /// odejmowanie z nasyceniem (|a-b| = sat(a-b) | sat(b-a)); kanal miesci sie w tolerancji,
    /// gdy po nasyceniu o tolerancje zostaje bajt 0.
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

            // Wyzeruj kanal alfa kazdego pixela - nie bierzemy go pod uwage.
            Vector256<uint> masked = Avx2.And(absDiff.AsUInt32(), alphaMaskVec);

            // Kanal w tolerancji <=> bajt == 0 po odjeciu tolerancji z nasyceniem.
            Vector256<byte> within = Avx2.SubtractSaturate(masked.AsByte(), toleranceVec);

            // Pixel pasuje <=> wszystkie 4 bajty == 0 <=> caly uint == 0.
            Vector256<uint> matched = Avx2.CompareEqual(within.AsUInt32(), zeroVec);

            if (Avx2.MoveMask(matched.AsByte()) != 0)
            {
                return true;
            }
        }

        // Ogon: mniej niz 8 pixeli, ktore nie weszly do wektora.
        return ScanScalarFrom(i, pixelCount, target, tolerance);
    }

    private bool ScanScalar(int pixelCount, Pixel target, int tolerance)
        => ScanScalarFrom(0, pixelCount, target, tolerance);

    /// <summary>
    /// Bezgaleziowy test tolerancji: roznica miesci sie w [-tol, tol]
    /// <=> (uint)(diff + tol) &lt;= 2*tol (przekroczenie ujemne zawija sie w duza liczbe).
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

        // Format pulpitu moze sie zmienic miedzy monitorami - wymus odtworzenie staging.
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
