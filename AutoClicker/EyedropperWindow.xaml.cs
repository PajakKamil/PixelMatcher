using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AutoClicker.Services;

namespace AutoClicker;

/// <summary>
/// Eyedropper: shows a full-screen frozen screenshot of the entire desktop and lets the
/// user pick the color of any pixel with the mouse. The screenshot is opaque, so the
/// window captures the mouse everywhere and the color is read directly from the bitmap.
/// </summary>
public partial class EyedropperWindow : Window
{
    // Offset, in pixels, between the cursor and the preview panel.
    private const double PreviewCursorOffset = 24;

    private const int BytesPerPixel = 4;

    private readonly BitmapSource _screenshot;
    private readonly byte[] _pixel = new byte[BytesPerPixel];

    /// <summary>The picked color - only valid when <see cref="Window.ShowDialog"/> returns true.</summary>
    public Color PickedColor { get; private set; }

    private EyedropperWindow()
    {
        InitializeComponent();

        _screenshot = ScreenCapture.CaptureVirtualScreen();
        ScreenImage.Source = _screenshot;

        // Cover the entire virtual desktop (all monitors). SystemParameters values are in DIPs.
        Left = SystemParameters.VirtualScreenLeft;
        Top = SystemParameters.VirtualScreenTop;
        Width = SystemParameters.VirtualScreenWidth;
        Height = SystemParameters.VirtualScreenHeight;

        Root.MouseMove += Root_MouseMove;
        Root.MouseLeftButtonDown += Root_MouseLeftButtonDown;
        MouseRightButtonDown += (_, _) => Cancel();
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Cancel(); };
        Loaded += (_, _) =>
        {
            Activate();
            UpdatePreview(Mouse.GetPosition(ScreenImage));
        };
    }

    /// <summary>
    /// Opens the eyedropper modally and returns the picked color, or <c>null</c> if canceled.
    /// </summary>
    public static Color? Pick(Window? owner)
    {
        var picker = new EyedropperWindow { Owner = owner };
        return picker.ShowDialog() == true ? picker.PickedColor : null;
    }

    private void Root_MouseMove(object sender, MouseEventArgs e)
        => UpdatePreview(e.GetPosition(ScreenImage));

    private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        PickedColor = SampleAt(e.GetPosition(ScreenImage));
        DialogResult = true;
    }

    private void Cancel()
    {
        if (!DialogResult.HasValue)
            DialogResult = false;
    }

    /// <summary>Reads the color of the frozen screenshot at the given Image-control coordinates.</summary>
    private Color SampleAt(Point positionInImage)
    {
        // The Image is stretched (Stretch=Fill) to the window size in DIPs - convert to screenshot pixels.
        double scaleX = _screenshot.PixelWidth / ScreenImage.ActualWidth;
        double scaleY = _screenshot.PixelHeight / ScreenImage.ActualHeight;

        int px = Math.Clamp((int)(positionInImage.X * scaleX), 0, _screenshot.PixelWidth - 1);
        int py = Math.Clamp((int)(positionInImage.Y * scaleY), 0, _screenshot.PixelHeight - 1);

        _screenshot.CopyPixels(new Int32Rect(px, py, 1, 1), _pixel, BytesPerPixel, 0);
        return Color.FromRgb(_pixel[2], _pixel[1], _pixel[0]); // Bgra32 -> R, G, B
    }

    private void UpdatePreview(Point positionInImage)
    {
        Color color = SampleAt(positionInImage);
        PreviewSwatch.Background = new SolidColorBrush(color);
        PreviewLabel.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}    ({color.R}, {color.G}, {color.B})";

        // By default the panel sits below-right of the cursor; flip it when near a screen edge.
        double x = positionInImage.X + PreviewCursorOffset;
        double y = positionInImage.Y + PreviewCursorOffset;

        if (x + PreviewPanel.ActualWidth > ScreenImage.ActualWidth)
            x = positionInImage.X - PreviewCursorOffset - PreviewPanel.ActualWidth;
        if (y + PreviewPanel.ActualHeight > ScreenImage.ActualHeight)
            y = positionInImage.Y - PreviewCursorOffset - PreviewPanel.ActualHeight;

        PreviewPanel.Margin = new Thickness(x, y, 0, 0);
    }
}
