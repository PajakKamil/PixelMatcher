using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using AutoClicker.Services;

namespace AutoClicker;

/// <summary>
/// A transparent overlay spanning the entire desktop, on which a rectangle around
/// the cursor is drawn.
/// </summary>
public partial class OverlayWindow : Window
{
    public OverlayWindow()
    {
        InitializeComponent();

        // Cover the entire virtual desktop (all monitors). SystemParameters values are in DIPs.
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        SourceInitialized += OnSourceInitialized;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        // Makes the window "click-through" - clicks reach the windows underneath.
        var hwnd = new WindowInteropHelper(this).Handle;
        int exStyle = Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE);
        Native.SetWindowLong(hwnd, Native.GWL_EXSTYLE,
            exStyle | Native.WS_EX_TRANSPARENT | Native.WS_EX_LAYERED);
    }

    /// <summary>
    /// Draws a rectangle centered on the cursor.
    /// </summary>
    /// <param name="cursorPhysicalX">Cursor X position in physical pixels (from GetCursorPos).</param>
    /// <param name="cursorPhysicalY">Cursor Y position in physical pixels (from GetCursorPos).</param>
    /// <param name="sizeX">Rectangle width.</param>
    /// <param name="sizeY">Rectangle height.</param>
    public void UpdateRectangle(int cursorPhysicalX, int cursorPhysicalY, double sizeX, double sizeY)
    {
        // GetCursorPos returns physical pixels; the WPF Canvas uses DIPs - convert via DPI.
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