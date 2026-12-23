using System.Globalization;

namespace ToolsInventory.Domain.Appearance;

/// <summary>A colour. The only accepted form is #RRGGBB, so nothing else can reach the style sheet (SEC-19).</summary>
public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public static readonly RgbColor White = new(255, 255, 255);
    public static readonly RgbColor Black = new(0, 0, 0);

    /// <summary>Relative luminance as defined by WCAG 2.2, from 0 to 1.</summary>
    public double Luminance
    {
        get
        {
            return (0.2126 * Linear(R)) + (0.7152 * Linear(G)) + (0.0722 * Linear(B));

            static double Linear(byte channel)
            {
                var c = channel / 255d;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
        }
    }

    public static bool TryParse(string? text, out RgbColor color)
    {
        color = default;
        if (text is not { Length: 7 } || text[0] != '#' || !text.AsSpan(1).ContainsOnlyHexDigits())
        {
            return false;
        }

        var value = int.Parse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        color = new RgbColor((byte)(value >> 16), (byte)(value >> 8), (byte)value);
        return true;
    }

    public static RgbColor Parse(string text) =>
        TryParse(text, out var color) ? color : throw new FormatException("A colour must be written as #RRGGBB.");

    /// <summary>Contrast ratio of WCAG 2.2, from 1 to 21.</summary>
    public double ContrastWith(RgbColor other)
    {
        var (a, b) = (Luminance, other.Luminance);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    /// <summary>Mixes this colour with another one: 0 is this colour, 1 the other.</summary>
    public RgbColor Mix(RgbColor other, double amount)
    {
        return new RgbColor(Channel(R, other.R), Channel(G, other.G), Channel(B, other.B));

        byte Channel(byte from, byte to) => (byte)Math.Round(from + ((to - from) * amount));
    }

    /// <summary>White or black, whichever is easier to read on this colour. One of the two always reaches 4.5.</summary>
    public RgbColor ReadableText() => ContrastWith(White) >= ContrastWith(Black) ? White : Black;

    /// <summary>
    /// The closest shade of this colour that reaches the contrast on the background. Hue and saturation do not change:
    /// only the lightness moves, one step at a time, in the direction that helps.
    /// </summary>
    public RgbColor AdjustedFor(RgbColor background, double minimum)
    {
        if (ContrastWith(background) >= minimum)
        {
            return this;
        }

        var (hue, saturation, lightness) = ToHsl();
        var step = background.ReadableText() == White ? 0.01 : -0.01;
        for (var l = lightness + step; l is > 0 and < 1; l += step)
        {
            var candidate = FromHsl(hue, saturation, l);
            if (candidate.ContrastWith(background) >= minimum)
            {
                return candidate;
            }
        }

        return background.ReadableText();
    }

    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"#{R:X2}{G:X2}{B:X2}");

    private (double Hue, double Saturation, double Lightness) ToHsl()
    {
        var (r, g, b) = (R / 255d, G / 255d, B / 255d);
        var (max, min) = (Math.Max(r, Math.Max(g, b)), Math.Min(r, Math.Min(g, b)));
        var lightness = (max + min) / 2;
        var delta = max - min;
        if (delta == 0)
        {
            return (0, 0, lightness);
        }

        var saturation = delta / (1 - Math.Abs((2 * lightness) - 1));
        var hue = max == r ? ((g - b) / delta) % 6 : max == g ? ((b - r) / delta) + 2 : ((r - g) / delta) + 4;
        return ((hue + 6) % 6, saturation, lightness);
    }

    private static RgbColor FromHsl(double hue, double saturation, double lightness)
    {
        var c = (1 - Math.Abs((2 * lightness) - 1)) * saturation;
        var x = c * (1 - Math.Abs((hue % 2) - 1));
        var m = lightness - (c / 2);
        var (r, g, b) = (int)hue switch
        {
            0 => (c, x, 0d),
            1 => (x, c, 0d),
            2 => (0d, c, x),
            3 => (0d, x, c),
            4 => (x, 0d, c),
            _ => (c, 0d, x),
        };
        return new RgbColor(Channel(r + m), Channel(g + m), Channel(b + m));

        static byte Channel(double value) => (byte)Math.Round(Math.Clamp(value, 0, 1) * 255);
    }
}

internal static class HexDigits
{
    public static bool ContainsOnlyHexDigits(this ReadOnlySpan<char> text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}
