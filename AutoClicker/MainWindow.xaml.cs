using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AutoClicker.Services;

namespace AutoClicker;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private const int OverlayRefreshMs = 16; // ~60 odswiezen na sekunde
    private const int RecordHotkeyId = 9000; // dowolny unikalny identyfikator skrotu

    private readonly MouseService _mouseService;
    private OverlayWindow? _overlay;
    private DispatcherTimer? _overlayTimer;
    private IntPtr _hwnd;

    // Aktualnie wybrany globalny skrot (flagi MOD_* + wirtualny kod klawisza).
    private uint _hotkeyModifiers;
    private uint _hotkeyVk;

    // Blokuje zapis ustawien do Helpers w trakcie poczatkowego wypelniania pol.
    private bool _settingsReady;

    [Experimental("WPF0001")]
    public MainWindow(MouseService mouseService)
    {
        _mouseService = mouseService;
        InitializeComponent();
        this.ThemeMode = ThemeMode.Dark;
        LoadDetectionSettings();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // Globalny skrot dziala niezaleznie od tego, ktore okno ma fokus.
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(HwndHook);

        // Domyslny skrot: Ctrl+Alt+]
        _hotkeyModifiers = Native.MOD_CONTROL | Native.MOD_ALT;
        _hotkeyVk = Native.VK_OEM_6;

        if (!TryRegisterRecordHotkey(_hotkeyModifiers, _hotkeyVk))
        {
            MessageBox.Show(
                "Nie udalo sie zarejestrowac domyslnego skrotu - mozesz ustawic wlasny w polu na gorze okna.",
                "Auto Clicker", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        TxtHotkey.Text = FormatHotkey(_hotkeyModifiers, _hotkeyVk);
    }

    protected override void OnClosed(EventArgs e)
    {
        Native.UnregisterHotKey(_hwnd, RecordHotkeyId);
        base.OnClosed(e);
    }

    private IntPtr HwndHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == RecordHotkeyId)
        {
            ToggleRecording();
            handled = true;
        }

        return IntPtr.Zero;
    }

    /// <summary>
    /// Wyrejestrowuje poprzedni skrot i rejestruje nowy. Zwraca false, gdy kombinacja jest zajeta.
    /// </summary>
    private bool TryRegisterRecordHotkey(uint modifiers, uint virtualKey)
    {
        Native.UnregisterHotKey(_hwnd, RecordHotkeyId);
        return Native.RegisterHotKey(_hwnd, RecordHotkeyId, modifiers | Native.MOD_NOREPEAT, virtualKey);
    }

    private void HotkeyBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Na czas nagrywania wylaczamy skrot, zeby sam siebie nie wyzwalal.
        Native.UnregisterHotKey(_hwnd, RecordHotkeyId);
        TxtHotkey.Text = "Press a key combination...";
    }

    private void HotkeyBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Przywracamy aktualny skrot (np. gdy uzytkownik wyszedl bez wyboru).
        TryRegisterRecordHotkey(_hotkeyModifiers, _hotkeyVk);
        TxtHotkey.Text = FormatHotkey(_hotkeyModifiers, _hotkeyVk);
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;

        // Przy wcisnietym Alt prawdziwy klawisz trafia do SystemKey.
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            Keyboard.ClearFocus(); // anuluj - LostKeyboardFocus przywroci poprzedni skrot
            return;
        }

        // Ignorujemy same modyfikatory - czekamy na klawisz glowny.
        if (key is Key.LeftCtrl or Key.RightCtrl
                or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift
                or Key.LWin or Key.RWin)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;

        // Globalny skrot bez modyfikatora przechwytywalby zwykly klawisz w calym systemie.
        if (mods == ModifierKeys.None)
        {
            TxtHotkey.Text = "Add a modifier: Ctrl, Alt or Shift";
            return;
        }

        uint win32Mods = ToWin32Modifiers(mods);
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);

        if (TryRegisterRecordHotkey(win32Mods, vk))
        {
            _hotkeyModifiers = win32Mods;
            _hotkeyVk = vk;
            TxtHotkey.Text = FormatHotkey(win32Mods, vk);
            Keyboard.ClearFocus(); // zakoncz nagrywanie
        }
        else
        {
            TxtHotkey.Text = "Combination unavailable - try another";
        }
    }

    private static uint ToWin32Modifiers(ModifierKeys mods)
    {
        uint result = 0;
        if (mods.HasFlag(ModifierKeys.Control)) result |= Native.MOD_CONTROL;
        if (mods.HasFlag(ModifierKeys.Alt)) result |= Native.MOD_ALT;
        if (mods.HasFlag(ModifierKeys.Shift)) result |= Native.MOD_SHIFT;
        if (mods.HasFlag(ModifierKeys.Windows)) result |= Native.MOD_WIN;
        return result;
    }

    private static string FormatHotkey(uint win32Mods, uint virtualKey)
    {
        var parts = new List<string>();
        if ((win32Mods & Native.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((win32Mods & Native.MOD_ALT) != 0) parts.Add("Alt");
        if ((win32Mods & Native.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((win32Mods & Native.MOD_WIN) != 0) parts.Add("Win");
        parts.Add(KeyDisplayName(KeyInterop.KeyFromVirtualKey((int)virtualKey)));
        return string.Join(" + ", parts);
    }

    /// <summary>
    /// Czytelna nazwa klawisza - upraszcza brzydkie nazwy z enuma Key (D1 -> 1, OemCloseBrackets -> ]).
    /// </summary>
    private static string KeyDisplayName(Key key) => key switch
    {
        >= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => "NumPad " + (key - Key.NumPad0),
        Key.OemOpenBrackets => "[",
        Key.OemCloseBrackets => "]",
        Key.OemComma => ",",
        Key.OemPeriod => ".",
        Key.OemMinus => "-",
        Key.OemPlus => "=",
        Key.OemQuestion => "/",
        Key.OemTilde => "`",
        Key.OemPipe or Key.OemBackslash => "\\",
        Key.OemSemicolon => ";",
        Key.OemQuotes => "'",
        _ => key.ToString()
    };

    private void NumberValidationTextBox(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !char.IsDigit(e.Text, e.Text.Length - 1);
    }

    private void TextBoxPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (e.DataObject.GetDataPresent(typeof(string)))
        {
            string? text = (string)e.DataObject.GetData(typeof(string));
            if (!text.All(char.IsDigit))
            {
                e.CancelCommand();
            }
        }
        else
        {
            e.CancelCommand();
        }
    }

    /// <summary>
    /// Wczytuje biezace ustawienia z <see cref="Helpers"/> do kontrolek i podpina color picker.
    /// </summary>
    private void LoadDetectionSettings()
    {
        SyncNumericSettingTexts();

        Color color = ToColor(Helpers.Lfp);
        Picker.SetColor(color);
        UpdateColorSwatch(color);
        Picker.ColorChanged += Picker_ColorChanged;

        _settingsReady = true;
    }

    /// <summary>Przepisuje liczbowe ustawienia z <see cref="Helpers"/> do pol tekstowych.</summary>
    private void SyncNumericSettingTexts()
    {
        TxtTolerance.Text = Helpers.Tolerance.ToString();
        TxtInterval.Text = Helpers.ScanIntervalMs.ToString();
    }

    private void TxtTolerance_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingsReady)
            return;

        if (int.TryParse(TxtTolerance.Text, out int value))
            Helpers.Tolerance = Math.Clamp(value, Helpers.MinTolerance, Helpers.MaxTolerance);
    }

    private void TxtInterval_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingsReady)
            return;

        if (int.TryParse(TxtInterval.Text, out int value))
            Helpers.ScanIntervalMs = Math.Clamp(value, Helpers.MinScanIntervalMs, Helpers.MaxScanIntervalMs);
    }

    /// <summary>
    /// Po opuszczeniu pola przywraca w nim wartosc faktycznie zapisana w ustawieniach,
    /// dzieki czemu tekst nie "klamie" (np. po wpisaniu liczby spoza zakresu).
    /// </summary>
    private void Setting_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_settingsReady)
            SyncNumericSettingTexts();
    }

    private void ColorSwatchButton_Click(object sender, RoutedEventArgs e)
        => ColorPickerPopup.IsOpen = !ColorPickerPopup.IsOpen;

    private void Picker_ColorChanged(object? sender, Color color)
    {
        Helpers.Lfp = ToPixel(color);
        UpdateColorSwatch(color);
    }

    /// <summary>Aktualizuje kafelek koloru i etykiete HEX przy przycisku wyboru koloru.</summary>
    private void UpdateColorSwatch(Color color)
    {
        ColorChip.Background = new SolidColorBrush(color);
        ColorHexLabel.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private static Color ToColor(Pixel p) => Color.FromRgb(p.R, p.G, p.B);

    private static Pixel ToPixel(Color c) => new(c.R, c.G, c.B);

    private void BtnStartScanPixels(object sender, MouseButtonEventArgs e)
    {
        ToggleRecording();
    }

    private void ToggleRecording()
    {
        BtnRecord.Tag = (string)BtnRecord.Tag == "1" ? "0" : "1";
        bool recording = (string)BtnRecord.Tag == "1";
        BtnRecord.Content = recording ? "Stop recording" : "Start recording";
        _mouseService.ToggleRecording();

        if (recording)
            StartOverlay();
        else
            StopOverlay();
    }

    private void StartOverlay()
    {
        ColorPickerPopup.IsOpen = false;

        // Tworzymy swieze okno przy kazdym starcie - unika to bledow ze starym stanem okna.
        _overlay = new OverlayWindow { Owner = this };
        _overlay.Show();

        if (int.TryParse(TxtX.Text, out int sizeX) && int.TryParse(TxtY.Text, out int sizeY))
        {
            Helpers.PatternOffsetX = sizeX;
            Helpers.PatternOffsetY = sizeY;
        }
        
        _overlayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(OverlayRefreshMs) };
        _overlayTimer.Tick += OverlayTimerTick;
        _overlayTimer.Start();
    }

    private void StopOverlay()
    {
        if (_overlayTimer != null)
        {
            _overlayTimer.Stop();
            _overlayTimer.Tick -= OverlayTimerTick;
            _overlayTimer = null;
        }

        _overlay?.Close();
        _overlay = null;
    }

    private void OverlayTimerTick(object? sender, EventArgs e)
    {
        if (_overlay == null)
            return;

        if (!int.TryParse(TxtX.Text, out int sizeX) || !int.TryParse(TxtY.Text, out int sizeY))
            return;

        if (Native.GetCursorPos(out var cursor))
            _overlay.UpdateRectangle(cursor.X, cursor.Y, sizeX, sizeY);
    }
}