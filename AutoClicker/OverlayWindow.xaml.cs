using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using AutoClicker.Services;

namespace AutoClicker;

/// <summary>
/// Przezroczysta nakladka na caly pulpit, na ktorej rysowany jest prostokat wokol kursora.
/// </summary>
public partial class OverlayWindow : Window
{
    public OverlayWindow()
    {
        InitializeComponent();

        // Pokryj caly wirtualny pulpit (wszystkie monitory). Wymiary SystemParameters sa w DIP.
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // Sprawia, ze okno jest "klikalne na wylot" - klikniecia trafiaja do okien pod spodem.
        var hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE,
            exStyle | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED);
    }

    /// <summary>
    /// Rysuje prostokat wysrodkowany na kursorze.
    /// </summary>
    /// <param name="cursorPhysicalX">Pozycja X kursora w pikselach fizycznych (z GetCursorPos).</param>
    /// <param name="cursorPhysicalY">Pozycja Y kursora w pikselach fizycznych (z GetCursorPos).</param>
    /// <param name="sizeX">Szerokosc prostokata.</param>
    /// <param name="sizeY">Wysokosc prostokata.</param>
    public void UpdateRectangle(int cursorPhysicalX, int cursorPhysicalY, double sizeX, double sizeY)
    {
        // GetCursorPos zwraca piksele fizyczne; WPF Canvas uzywa DIP -> przeliczamy przez DPI.
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        double cursorX = cursorPhysicalX / dpi.DpiScaleX - SystemParameters.VirtualScreenLeft;
        double cursorY = cursorPhysicalY / dpi.DpiScaleY - SystemParameters.VirtualScreenTop;

        CursorRect.Width = sizeX;
        CursorRect.Height = sizeY;
        Canvas.SetLeft(CursorRect, cursorX - sizeX / 2);
        Canvas.SetTop(CursorRect, cursorY - sizeY / 2);
        CursorRect.Visibility = Visibility.Visible;
    }
}