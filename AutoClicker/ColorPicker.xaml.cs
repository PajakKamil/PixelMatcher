using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AutoClicker;

/// <summary>
/// Color picker control: saturation/value square (HSV), hue bar, HEX/RGB inputs,
/// and an eyedropper for picking the color of any pixel on the screen.
/// </summary>
public partial class ColorPicker : UserControl
{
    // Dimensions of the interactive elements - must match the values from XAML.
    private const double SvBoxWidth = 220;
    private const double SvBoxHeight = 170;
    private const double HueBoxHeight = 170;
    private const double SvThumbSize = 14;
    private const double HueThumbHeight = 6;

    private const double HueMaxDegrees = 360;
    private const int ChannelMax = 255;
    private const int HexDigitCount = 6;

    // Source of truth: hue/saturation/value. RGB and HEX are derived from them.
    private double _hue;        // 0..360
    private double _saturation; // 0..1
    private double _value;      // 0..1

    // Prevents feedback loops while <see cref="Refresh"/> writes text into the fields itself.
    private bool _updating;

    /// <summary>Raised on every color change (drag, typing, eyedropper).</summary>
    public event EventHandler<Color>? ColorChanged;

    public Color SelectedColor { get; private set; } = Colors.White;

    public ColorPicker()
    {
        InitializeComponent();
        SetColor(Colors.White, raiseEvent: false);
    }

    /// <summary>Sets the color from outside - without raising <see cref="ColorChanged"/>.</summary>
    public void SetColor(Color color) => SetColor(color, raiseEvent: false);

    private void SetColor(Color color, bool raiseEvent)
    {
        (_hue, _saturation, _value) = RgbToHsv(color.R, color.G, color.B);
        SelectedColor = color;
        Refresh();

        if (raiseEvent)
            ColorChanged?.Invoke(this, SelectedColor);
    }

    /// <summary>Converts HSV to a color and refreshes the view - after a change in the SV field or hue bar.</summary>
    private void ApplyHsv()
    {
        var (r, g, b) = HsvToRgb(_hue, _saturation, _value);
        SelectedColor = Color.FromRgb(r, g, b);
        Refresh();
        ColorChanged?.Invoke(this, SelectedColor);
    }

    /// <summary>Synchronizes every view element with the current color and HSV values.</summary>
    private void Refresh()
    {
        _updating = true;

        var (hr, hg, hb) = HsvToRgb(_hue, 1, 1);
        SvHueLayer.Fill = new SolidColorBrush(Color.FromRgb(hr, hg, hb));

        Canvas.SetLeft(SvThumb, _saturation * SvBoxWidth - SvThumbSize / 2);
        Canvas.SetTop(SvThumb, (1 - _value) * SvBoxHeight - SvThumbSize / 2);
        SvThumb.Fill = new SolidColorBrush(SelectedColor);

        Canvas.SetTop(HueThumb, _hue / HueMaxDegrees * HueBoxHeight - HueThumbHeight / 2);

        PreviewSwatch.Background = new SolidColorBrush(SelectedColor);
        HexBox.Text = FormatHex(SelectedColor);
        RBox.Text = SelectedColor.R.ToString();
        GBox.Text = SelectedColor.G.ToString();
        BBox.Text = SelectedColor.B.ToString();

        _updating = false;
    }

    // ===== Saturation/value square =====

    private void SvBox_MouseDown(object sender, MouseButtonEventArgs e)
    {
        SvBox.CaptureMouse();
        UpdateSvFromPoint(e.GetPosition(SvBox));
    }

    private void SvBox_MouseMove(object sender, MouseEventArgs e)
    {
        if (SvBox.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            UpdateSvFromPoint(e.GetPosition(SvBox));
    }

    private void SvBox_MouseUp(object sender, MouseButtonEventArgs e) => SvBox.ReleaseMouseCapture();

    private void UpdateSvFromPoint(Point p)
    {
        _saturation = Math.Clamp(p.X / SvBoxWidth, 0, 1);
        _value = Math.Clamp(1 - p.Y / SvBoxHeight, 0, 1);
        ApplyHsv();
    }

    // ===== Hue bar =====

    private void HueBox_MouseDown(object sender, MouseButtonEventArgs e)
    {
        HueBox.CaptureMouse();
        UpdateHueFromPoint(e.GetPosition(HueBox));
    }

    private void HueBox_MouseMove(object sender, MouseEventArgs e)
    {
        if (HueBox.IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed)
            UpdateHueFromPoint(e.GetPosition(HueBox));
    }

    private void HueBox_MouseUp(object sender, MouseButtonEventArgs e) => HueBox.ReleaseMouseCapture();

    private void UpdateHueFromPoint(Point p)
    {
        _hue = Math.Clamp(p.Y / HueBoxHeight, 0, 1) * HueMaxDegrees;
        ApplyHsv();
    }

    // ===== Text fields =====

    private void HexBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            CommitHex();
    }

    private void HexBox_LostFocus(object sender, RoutedEventArgs e) => CommitHex();

    private void CommitHex()
    {
        if (_updating)
            return;

        if (TryParseHex(HexBox.Text, out Color color))
            SetColor(color, raiseEvent: true);
        else
            Refresh(); // invalid entry - restore the correct value into the field
    }

    private void RgbBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_updating)
            return;

        SetColor(
            Color.FromRgb(
                ParseChannel(RBox.Text, SelectedColor.R),
                ParseChannel(GBox.Text, SelectedColor.G),
                ParseChannel(BBox.Text, SelectedColor.B)),
            raiseEvent: true);
    }

    private void DigitOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        => e.Handled = !e.Text.All(char.IsDigit);

    // ===== Eyedropper =====

    private void EyedropperButton_Click(object sender, RoutedEventArgs e)
    {
        Color? picked = EyedropperWindow.Pick(Window.GetWindow(this));
        if (picked is { } color)
            SetColor(color, raiseEvent: true);
    }

    // ===== Helpers =====

    private static byte ParseChannel(string text, byte fallback)
        => int.TryParse(text, out int v) ? (byte)Math.Clamp(v, 0, ChannelMax) : fallback;

    private static string FormatHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    private static bool TryParseHex(string text, out Color color)
    {
        color = Colors.Black;
        string s = text.Trim().TrimStart('#');

        if (s.Length != HexDigitCount
            || !int.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
        {
            return false;
        }

        color = Color.FromRgb((byte)((v >> 16) & 0xFF), (byte)((v >> 8) & 0xFF), (byte)(v & 0xFF));
        return true;
    }

    /// <summary>RGB -> HSV conversion. Returns hue 0..360 and saturation/value 0..1.</summary>
    private static (double h, double s, double v) RgbToHsv(byte r, byte g, byte b)
    {
        double rd = r / 255.0, gd = g / 255.0, bd = b / 255.0;
        double max = Math.Max(rd, Math.Max(gd, bd));
        double min = Math.Min(rd, Math.Min(gd, bd));
        double delta = max - min;

        double h = 0;
        if (delta > 0)
        {
            if (max == rd) h = 60 * ((gd - bd) / delta % 6);
            else if (max == gd) h = 60 * ((bd - rd) / delta + 2);
            else h = 60 * ((rd - gd) / delta + 4);
        }
        if (h < 0) h += 360;

        double s = max <= 0 ? 0 : delta / max;
        return (h, s, max);
    }

    /// <summary>HSV -> RGB conversion. Hue in degrees, saturation/value 0..1.</summary>
    private static (byte r, byte g, byte b) HsvToRgb(double h, double s, double v)
    {
        h %= 360;
        if (h < 0) h += 360;

        double c = v * s;
        double x = c * (1 - Math.Abs(h / 60.0 % 2 - 1));
        double m = v - c;

        (double r, double g, double b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };

        return (ToByte(r + m), ToByte(g + m), ToByte(b + m));
    }

    private static byte ToByte(double channel) => (byte)Math.Round(Math.Clamp(channel, 0, 1) * 255);
}
