using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AutoClicker.Services;

/// <summary>
/// Jednorazowe przechwycenie calego wirtualnego pulpitu do obrazu WPF.
/// Uzywane przez pipete - to pojedyncze wywolanie, wiec GDI BitBlt jest tu w pelni
/// wystarczajacy (brak goracej petli, w odroznieniu od skanera regionu).
/// </summary>
internal static class ScreenCapture
{
    private const uint SRCCOPY = 0x00CC0020;

    // Indeksy GetSystemMetrics opisujace prostokat wirtualnego pulpitu (wszystkie monitory).
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    /// <summary>
    /// Zwraca zamrozony zrzut calego wirtualnego pulpitu w formacie Bgra32.
    /// </summary>
    public static BitmapSource CaptureVirtualScreen()
    {
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int height = GetSystemMetrics(SM_CYVIRTUALSCREEN);

        IntPtr screenDc = GetDC(IntPtr.Zero);
        IntPtr memoryDc = CreateCompatibleDC(screenDc);
        IntPtr bitmap = CreateCompatibleBitmap(screenDc, width, height);
        IntPtr previousBitmap = SelectObject(memoryDc, bitmap);

        try
        {
            BitBlt(memoryDc, 0, 0, width, height, screenDc, x, y, SRCCOPY);

            BitmapSource raw = Imaging.CreateBitmapSourceFromHBitmap(
                bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());

            // Ujednolicamy format - dzieki temu odczyt pojedynczego piksela ma staly uklad bajtow.
            var converted = new FormatConvertedBitmap(raw, PixelFormats.Bgra32, null, 0);
            converted.Freeze();
            return converted;
        }
        finally
        {
            SelectObject(memoryDc, previousBitmap);
            DeleteObject(bitmap);
            DeleteDC(memoryDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDC(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteDC(IntPtr hdc);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int width, int height);

    [DllImport("gdi32.dll")]
    private static extern IntPtr SelectObject(IntPtr hdc, IntPtr h);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr ho);

    [DllImport("gdi32.dll")]
    private static extern bool BitBlt(IntPtr hdc, int x, int y, int cx, int cy,
        IntPtr hdcSrc, int x1, int y1, uint rop);
}
