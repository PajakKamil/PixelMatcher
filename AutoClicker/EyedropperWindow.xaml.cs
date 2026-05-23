using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AutoClicker.Services;

namespace AutoClicker;

/// <summary>
/// Pipeta: pokazuje zamrozony zrzut calego pulpitu na pelnym ekranie i pozwala
/// klawiszem myszy pobrac kolor dowolnego piksela. Zrzut jest nieprzezroczysty,
/// dzieki czemu okno odbiera mysz wszedzie, a kolor czytany jest dokladnie z bitmapy.
/// </summary>
public partial class EyedropperWindow : Window
{
    // O tyle pikseli panel podgladu jest odsuniety od kursora.
    private const double PreviewCursorOffset = 24;

    private const int BytesPerPixel = 4;

    private readonly BitmapSource _screenshot;
    private readonly byte[] _pixel = new byte[BytesPerPixel];

    /// <summary>Pobrany kolor - wazny tylko gdy <see cref="Window.ShowDialog"/> zwroci true.</summary>
    public Color PickedColor { get; private set; }

    private EyedropperWindow()
    {
        InitializeComponent();

        _screenshot = ScreenCapture.CaptureVirtualScreen();
        ScreenImage.Source = _screenshot;

        // Pokryj caly wirtualny pulpit (wszystkie monitory). Wymiary SystemParameters sa w DIP.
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
    /// Otwiera pipete modalnie i zwraca pobrany kolor albo <c>null</c>, gdy anulowano.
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

    /// <summary>Czyta kolor zamrozonego zrzutu w punkcie podanym we wspolrzednych kontrolki Image.</summary>
    private Color SampleAt(Point positionInImage)
    {
        // Image jest rozciagniety (Stretch=Fill) na rozmiar okna w DIP - przeliczamy na piksele zrzutu.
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

        // Domyslnie panel jest na prawo-dol od kursora; przy krawedzi ekranu odbijamy go.
        double x = positionInImage.X + PreviewCursorOffset;
        double y = positionInImage.Y + PreviewCursorOffset;

        if (x + PreviewPanel.ActualWidth > ScreenImage.ActualWidth)
            x = positionInImage.X - PreviewCursorOffset - PreviewPanel.ActualWidth;
        if (y + PreviewPanel.ActualHeight > ScreenImage.ActualHeight)
            y = positionInImage.Y - PreviewCursorOffset - PreviewPanel.ActualHeight;

        PreviewPanel.Margin = new Thickness(x, y, 0, 0);
    }
}
