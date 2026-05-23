using System.Runtime.CompilerServices;

namespace AutoClicker;

/// <summary>
/// A pixel color. readonly struct with byte fields: it takes 3 bytes, fits in a register,
/// and produces no defensive copies or getter calls.
/// </summary>
public readonly struct Pixel(byte r, byte g, byte b)
{
    public readonly byte R = r;
    public readonly byte G = g;
    public readonly byte B = b;

    public override string ToString() => $"({R}, {G}, {B})";
    public static explicit operator string(Pixel pixel) => $"({pixel.R}, {pixel.G}, {pixel.B})";
}

public static class Helpers
{
    // Default values for detection settings.
    public const byte DefaultColorChannel = 255;
    public const int DefaultTolerance = 50;
    public const int DefaultScanIntervalMs = 6;

    // Allowed value ranges - used to validate input from the UI.
    public const int MinChannelValue = 0;
    public const int MaxChannelValue = 255;
    public const int MinTolerance = 0;
    public const int MaxTolerance = 255;
    public const int MinScanIntervalMs = 1;
    public const int MaxScanIntervalMs = 1000;

    /// <summary>The target pixel color to detect.</summary>
    public static Pixel Lfp = new(DefaultColorChannel, DefaultColorChannel, DefaultColorChannel);

    /// <summary>Maximum allowed difference per R/G/B channel.</summary>
    public static int Tolerance = DefaultTolerance;

    /// <summary>Delay between consecutive scans, in ms - read live by the scan loop.</summary>
    public static int ScanIntervalMs = DefaultScanIntervalMs;

    public static int PatternOffsetX = 10;
    public static int PatternOffsetY = 10;

    /// <summary>
    /// Checks whether <paramref name="current"/> falls within the tolerance of
    /// <see cref="Lfp"/> on each of the R, G, B channels.
    /// </summary>
    /// <param name="current">The pixel being tested.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool CheckIfPixelMatch(Pixel current)
    {
        uint span = (uint)(Tolerance << 1);
        return ((uint)(Lfp.R - current.R + Tolerance) <= span)
               & ((uint)(Lfp.G - current.G + Tolerance) <= span)
               & ((uint)(Lfp.B - current.B + Tolerance) <= span);
    }

}
