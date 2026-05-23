using System.Runtime.CompilerServices;

namespace AutoClicker;

/// <summary>
/// Kolor pixela. readonly struct z polami byte: zajmuje 3 bajty, miesci sie w rejestrze,
/// nie generuje kopii obronnych ani wywolan getterow.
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
    // Domyslne wartosci ustawien wykrywania.
    public const byte DefaultColorChannel = 255;
    public const int DefaultTolerance = 50;
    public const int DefaultScanIntervalMs = 6;

    // Dozwolone zakresy ustawien - uzywane do walidacji wejscia z UI.
    public const int MinChannelValue = 0;
    public const int MaxChannelValue = 255;
    public const int MinTolerance = 0;
    public const int MaxTolerance = 255;
    public const int MinScanIntervalMs = 1;
    public const int MaxScanIntervalMs = 1000;

    /// <summary>Szukany kolor pixela.</summary>
    public static Pixel Lfp = new(DefaultColorChannel, DefaultColorChannel, DefaultColorChannel);

    /// <summary>Maksymalna dozwolona roznica na kazdym z kanalow R/G/B.</summary>
    public static int Tolerance = DefaultTolerance;

    /// <summary>Odstep miedzy kolejnymi skanami w ms - czytany na zywo przez petle skanu.</summary>
    public static int ScanIntervalMs = DefaultScanIntervalMs;

    public static int PatternOffsetX = 10;
    public static int PatternOffsetY = 10;

    /// <summary>
    /// Sprawdza, czy <paramref name="current"/> miesci sie w tolerancji wzgledem
    /// <see cref="Lfp"/> na kazdym z kanałów R, G, B.
    /// </summary>
    /// <param name="tolerance">Maksymalna dozwolona roznica na kanal (>= 0).</param>
    /// <param name="current">Szukany pixel.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool CheckIfPixelMatch(Pixel current)
    {
        uint span = (uint)(Tolerance << 1);
        return ((uint)(Lfp.R - current.R + Tolerance) <= span)
               & ((uint)(Lfp.G - current.G + Tolerance) <= span)
               & ((uint)(Lfp.B - current.B + Tolerance) <= span);
    }

}