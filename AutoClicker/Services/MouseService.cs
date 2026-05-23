using System.Runtime.InteropServices;
using Microsoft.Extensions.Hosting;

namespace AutoClicker.Services;

internal static class Native
{
    [DllImport("user32.dll")]
    public static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("gdi32.dll")]
    public static extern uint GetPixel(IntPtr hdc, int x, int y);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);
    //LeftMouseClick
    [DllImport("user32.dll")]
    public static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    public const uint MOUSEEVENTF_LEFTUP = 0x0004;

    [DllImport("user32.dll")]
    public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

    public const int GWL_EXSTYLE = -20;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_LAYERED = 0x00080000;

    [DllImport("user32.dll")]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    public const int WM_HOTKEY = 0x0312;
    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;
    public const uint VK_OEM_6 = 0xDD; // klawisz ']' na standardowym ukladzie klawiatury

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }
}

public class MouseService : BackgroundService
{
    public static uint ReadPixelUnderCursor()
    {
        Native.GetCursorPos(out var p);
        var hdc = Native.GetDC(IntPtr.Zero);
        try
        {
            return Native.GetPixel(hdc, p.X, p.Y);
        }
        finally
        {
            Native.ReleaseDC(IntPtr.Zero, hdc);
        }
    }

    public static Pixel ReadPixelUnderCursorRgb()
    {
        uint c = ReadPixelUnderCursor();

        byte r = (byte)(c & 0xFF);
        byte g = (byte)((c >> 8) & 0xFF);
        byte b = (byte)((c >> 16) & 0xFF);
        return new Pixel(r, g, b);
    }


    private CancellationTokenSource? _recordingCts;

    public void ToggleRecording()
    {
        if (_recordingCts != null)
        {
            _recordingCts.Cancel();
            _recordingCts.Dispose();
            _recordingCts = null;
        }
        else
        {
            _recordingCts = new CancellationTokenSource();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Skaner trzyma zasoby GDI - tworzymy go raz na caly czas dzialania petli.
        using var scanner = new RegionScanner();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var cts = _recordingCts;
                if (cts != null && !cts.IsCancellationRequested)
                {
                    bool cursorRead;
                    Native.POINT mousePoint;
#if DEBUG
                    using (PerfLogger.Step("GetCursorPos"))
#endif
                    {
                        cursorRead = Native.GetCursorPos(out mousePoint);
                    }

                    bool match = false;
                    if (cursorRead)
                    {
#if DEBUG
                        using (PerfLogger.Step("ContainsMatch"))
#endif
                        {
                            match = scanner.ContainsMatch(mousePoint.X, mousePoint.Y,
                                Helpers.PatternOffsetX, Helpers.PatternOffsetY,
                                Helpers.Lfp, Helpers.Tolerance);
                        }
                    }

                    if (match)
                    {
#if DEBUG
                        using (PerfLogger.Step("ClickLeft"))
#endif
                        {
                            ClickLeft();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                // Pojedynczy blad nie moze ubic calej petli - logujemy i lecimy dalej.
                Console.WriteLine("Scan error: {0}", ex);
            }

            await Task.Delay(Helpers.ScanIntervalMs, stoppingToken).ContinueWith(_ => { }, stoppingToken);
        }
    }

    /// <summary>
    /// Pelne klikniecie lewym przyciskiem (wcisniecie + zwolnienie) w biezacej pozycji kursora.
    /// </summary>
    private static void ClickLeft()
    {
        Native.mouse_event(Native.MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        Native.mouse_event(Native.MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }

    public override void Dispose()
    {
        _recordingCts?.Cancel();
        _recordingCts?.Dispose();
        base.Dispose();
    }
}