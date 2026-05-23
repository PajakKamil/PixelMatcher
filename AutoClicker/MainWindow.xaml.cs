using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AutoClicker.Resources;
using AutoClicker.Services;

namespace AutoClicker;

/// <summary>
/// Interaction logic for MainWindow.xaml
/// </summary>
public partial class MainWindow : Window
{
    private const int OverlayRefreshMs = 16; // ~60 refreshes per second
    private const int RecordHotkeyId = 9000; // any unique hotkey identifier

    private readonly MouseService _mouseService;
    private OverlayWindow? _overlay;
    private DispatcherTimer? _overlayTimer;
    private IntPtr _hwnd;

    // Currently selected global shortcut (MOD_* flags + virtual key code).
    private uint _hotkeyModifiers;
    private uint _hotkeyVk;

    // Blocks writing settings back to Helpers while the controls are being populated.
    private bool _settingsReady;

    // Suppresses the SelectionChanged handler while the initial language is being selected.
    private bool _suppressLanguageChange;

    [Experimental("WPF0001")]
    public MainWindow(MouseService mouseService)
    {
        _mouseService = mouseService;
        InitializeComponent();
        this.ThemeMode = ThemeMode.Dark;
        LoadDetectionSettings();
        InitLanguageCombo();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        // A global hotkey works regardless of which window has focus.
        _hwnd = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(_hwnd)?.AddHook(HwndHook);

        // Default shortcut: Ctrl+Alt+]
        _hotkeyModifiers = Native.MOD_CONTROL | Native.MOD_ALT;
        _hotkeyVk = Native.VK_OEM_6;

        if (!TryRegisterRecordHotkey(_hotkeyModifiers, _hotkeyVk))
        {
            MessageBox.Show(
                Strings.HotkeyRegistrationFailed,
                Strings.AppTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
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
    /// Unregisters the previous shortcut and registers a new one. Returns false when
    /// the combination is already taken.
    /// </summary>
    private bool TryRegisterRecordHotkey(uint modifiers, uint virtualKey)
    {
        Native.UnregisterHotKey(_hwnd, RecordHotkeyId);
        return Native.RegisterHotKey(_hwnd, RecordHotkeyId, modifiers | Native.MOD_NOREPEAT, virtualKey);
    }

    private void HotkeyBox_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Disable the hotkey while recording so it cannot trigger itself.
        Native.UnregisterHotKey(_hwnd, RecordHotkeyId);
        TxtHotkey.Text = Strings.HotkeyPrompt;
    }

    private void HotkeyBox_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        // Restore the current shortcut (e.g. user left without picking one).
        TryRegisterRecordHotkey(_hotkeyModifiers, _hotkeyVk);
        TxtHotkey.Text = FormatHotkey(_hotkeyModifiers, _hotkeyVk);
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;

        // With Alt held, the real key arrives in SystemKey.
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            Keyboard.ClearFocus(); // cancel - LostKeyboardFocus will restore the previous shortcut
            return;
        }

        // Ignore bare modifiers - wait for the main key.
        if (key is Key.LeftCtrl or Key.RightCtrl
                or Key.LeftAlt or Key.RightAlt
                or Key.LeftShift or Key.RightShift
                or Key.LWin or Key.RWin)
        {
            return;
        }

        ModifierKeys mods = Keyboard.Modifiers;

        // A global hotkey without a modifier would swallow a plain key system-wide.
        if (mods == ModifierKeys.None)
        {
            TxtHotkey.Text = Strings.HotkeyNeedsModifier;
            return;
        }

        uint win32Mods = ToWin32Modifiers(mods);
        uint vk = (uint)KeyInterop.VirtualKeyFromKey(key);

        if (TryRegisterRecordHotkey(win32Mods, vk))
        {
            _hotkeyModifiers = win32Mods;
            _hotkeyVk = vk;
            TxtHotkey.Text = FormatHotkey(win32Mods, vk);
            Keyboard.ClearFocus(); // finish recording
        }
        else
        {
            TxtHotkey.Text = Strings.HotkeyUnavailable;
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
    /// Readable key name - simplifies ugly names from the Key enum (D1 -> 1, OemCloseBrackets -> ]).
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
    /// Loads the current settings from <see cref="Helpers"/> into the controls and wires up the color picker.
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

    /// <summary>Copies numeric settings from <see cref="Helpers"/> into the text fields.</summary>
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
    /// After the field loses focus, restore the value actually stored in settings so the
    /// text never "lies" (e.g. after typing an out-of-range number).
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

    /// <summary>Updates the color swatch and HEX label next to the color picker button.</summary>
    private void UpdateColorSwatch(Color color)
    {
        ColorChip.Background = new SolidColorBrush(color);
        ColorHexLabel.Text = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private static Color ToColor(Pixel p) => Color.FromRgb(p.R, p.G, p.B);

    private static Pixel ToPixel(Color c) => new(c.R, c.G, c.B);

    /// <summary>Selects the combo entry that matches the current UI culture.</summary>
    private void InitLanguageCombo()
    {
        string current = (Strings.Culture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName;

        _suppressLanguageChange = true;
        try
        {
            foreach (ComboBoxItem item in LanguageCombo.Items)
            {
                if ((item.Tag as string) == current)
                {
                    LanguageCombo.SelectedItem = item;
                    return;
                }
            }
            LanguageCombo.SelectedIndex = 0; // fallback to English
        }
        finally
        {
            _suppressLanguageChange = false;
        }
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressLanguageChange)
            return;

        if (LanguageCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string tag)
            return;

        var culture = CultureInfo.GetCultureInfo(tag);
        if (Equals(culture, Strings.Culture ?? CultureInfo.CurrentUICulture))
            return;

        Strings.Culture = culture;
        CultureInfo.CurrentUICulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;

        // x:Static bindings do not refresh in place, so swap the window for a fresh instance.
#pragma warning disable WPF0001
        var replacement = new MainWindow(_mouseService)
#pragma warning restore WPF0001
        {
            Left = Left,
            Top = Top,
            Width = Width,
            Height = Height,
            WindowState = WindowState
        };

        Application.Current.MainWindow = replacement;
        replacement.Show();
        Close();
    }

    private void BtnStartScanPixels(object sender, MouseButtonEventArgs e)
    {
        ToggleRecording();
    }

    private void ToggleRecording()
    {
        BtnRecord.Tag = (string)BtnRecord.Tag == "1" ? "0" : "1";
        bool recording = (string)BtnRecord.Tag == "1";
        BtnRecord.Content = recording ? Strings.ButtonStopRecording : Strings.ButtonStartRecording;
        _mouseService.ToggleRecording();

        if (recording)
            StartOverlay();
        else
            StopOverlay();
    }

    private void StartOverlay()
    {
        ColorPickerPopup.IsOpen = false;

        // Build a fresh window for every start - avoids errors from stale window state.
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
