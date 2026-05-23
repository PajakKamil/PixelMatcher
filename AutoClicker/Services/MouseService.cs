using System.Diagnostics;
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
    public const uint VK_OEM_6 = 0xDD; // the ']' key on the standard keyboard layout

    [DllImport("winmm.dll")]
    public static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("winmm.dll")]
    public static extern uint timeEndPeriod(uint uPeriod);

    public const uint TimerResolutionMs = 1;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }
}

public class MouseService : BackgroundService
{
    // Below this remaining-time threshold, the loop spin-waits instead of sleeping.
    // Thread.Sleep granularity, even with timeBeginPeriod(1), can drift by ~1 ms.
    private const long SpinThresholdMs = 2;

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


    private volatile bool _recording;

    public void ToggleRecording() => _recording = !_recording;

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // The scan loop runs on its own dedicated thread, not the thread pool, so its
        // timing is not subject to Task.Delay's ~15 ms timer quantum or to thread-pool
        // wake-up jitter. Stopwatch + Thread.Sleep/SpinWait gives us sub-ms cadence
        // once timeBeginPeriod(1) has lowered the system timer resolution.
        var thread = new Thread(() => ScanLoop(stoppingToken))
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
            Name = "AutoClicker-Scan",
        };
        thread.Start();

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        stoppingToken.Register(() =>
        {
            thread.Join();
            tcs.TrySetResult();
        });
        return tcs.Task;
    }

    private void ScanLoop(CancellationToken stoppingToken)
    {
        Native.timeBeginPeriod(Native.TimerResolutionMs);
        try
        {
            using var scanner = new RegionScanner();

            var sw = Stopwatch.StartNew();
            long nextTickMs = sw.ElapsedMilliseconds;

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    if (_recording)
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
                    // A single error must not kill the whole loop - log it and keep going.
                    Console.WriteLine("Scan error: {0}", ex);
                }

                nextTickMs += Helpers.ScanIntervalMs;
                long now = sw.ElapsedMilliseconds;
                // If a slow scan made us fall behind, resync the schedule instead of
                // burning through a catch-up burst of back-to-back iterations.
                if (nextTickMs < now)
                {
                    nextTickMs = now;
                    continue;
                }

                long remaining = nextTickMs - now;
                if (remaining > SpinThresholdMs)
                {
                    try
                    {
                        Thread.Sleep((int)(remaining - 1));
                    }
                    catch (ThreadInterruptedException)
                    {
                    }
                }
                while (sw.ElapsedMilliseconds < nextTickMs && !stoppingToken.IsCancellationRequested)
                {
                    Thread.SpinWait(64);
                }
            }
        }
        finally
        {
            Native.timeEndPeriod(Native.TimerResolutionMs);
        }
    }

    /// <summary>
    /// A full left-button click (press + release) at the current cursor position.
    /// </summary>
    private static void ClickLeft()
    {
        Native.mouse_event(Native.MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
        Native.mouse_event(Native.MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
    }

    public override void Dispose()
    {
        _recording = false;
        base.Dispose();
    }
}
