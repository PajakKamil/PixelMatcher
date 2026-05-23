#nullable enable
using System.Globalization;
using System.Resources;
using System.Runtime.CompilerServices;

namespace AutoClicker.Resources;

/// <summary>
/// Strongly-typed accessor for localized UI strings. The default culture (invariant)
/// is English; satellite assemblies (e.g. pl/AutoClicker.resources.dll) provide
/// translations selected via <see cref="Culture"/> or the current UI culture.
/// </summary>
public static class Strings
{
    private static readonly ResourceManager Manager =
        new("AutoClicker.Resources.Strings", typeof(Strings).Assembly);

    /// <summary>
    /// Overrides the culture used to look up strings. When <c>null</c>, the resource
    /// manager falls back to <see cref="CultureInfo.CurrentUICulture"/>.
    /// </summary>
    public static CultureInfo? Culture { get; set; }

    public static string AppTitle => Get();
    public static string AppSubtitle => Get();

    public static string CardControlHeader => Get();
    public static string CardDetectionHeader => Get();

    public static string LabelLanguage => Get();

    public static string LabelRecordingShortcut => Get();
    public static string TooltipHotkey => Get();

    public static string LabelScanArea => Get();
    public static string UnitPixels => Get();

    public static string LabelTolerance => Get();
    public static string HintTolerance => Get();

    public static string LabelTargetColor => Get();

    public static string LabelScanInterval => Get();
    public static string HintScanInterval => Get();

    public static string ButtonStartRecording => Get();
    public static string ButtonStopRecording => Get();

    public static string HotkeyRegistrationFailed => Get();
    public static string HotkeyPrompt => Get();
    public static string HotkeyNeedsModifier => Get();
    public static string HotkeyUnavailable => Get();

    public static string EyedropperButton => Get();
    public static string EyedropperHint => Get();

    public static string ErrorDirect3DDeviceCreation => Get();

    private static string Get([CallerMemberName] string key = "")
        => Manager.GetString(key, Culture) ?? key;
}
