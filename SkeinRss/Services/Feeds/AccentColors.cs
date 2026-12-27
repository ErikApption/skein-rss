using System.Text.RegularExpressions;
using SkiaSharp;

namespace SkeinRss.Services.Feeds;

/// <summary>Finds the main color of a feed icon, and adjusts it to read well as text on the light and dark themes.</summary>
public static partial class AccentColors
{
    // Page backgrounds of the two themes (the zinc theme of Blazor Blueprint): white, and hsl(240 10% 3.9%).
    private const double LightBackground = 1.0;
    private static readonly double DarkBackground = Luminance(0x09, 0x09, 0x0b);

    /// <summary>WCAG AA for normal text.</summary>
    public const double MinContrast = 4.5;

    private const int HueBuckets = 24;
    private const int SampleSize = 64;
    private const double MinSaturation = 0.25;
    private const double MinLightness = 0.15;
    private const double MaxLightness = 0.88;
    /// <summary>An icon needs this share of colorful pixels, otherwise it counts as black, white or gray.</summary>
    private const double MinColorfulShare = 0.04;

    [GeneratedRegex("^#[0-9a-f]{6}$")]
    private static partial Regex HexPattern();

    /// <summary>
    /// The dominant color of an image as #rrggbb, or null when it is undecodable or has no real color.
    /// Transparent, near white, near black and gray pixels are ignored. The rest are grouped by hue, and
    /// the hue group with the most color wins (neighbor groups count with it, so a gradient is not split).
    /// </summary>
    public static string? Extract(byte[] image)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(image));
        if (codec is null)
        {
            return null;
        }
        using var bitmap = SKBitmap.Decode(codec);
        if (bitmap is null || bitmap.Width == 0 || bitmap.Height == 0)
        {
            return null;
        }
        var step = Math.Max(1, Math.Max(bitmap.Width, bitmap.Height) / SampleSize);
        var weight = new double[HueBuckets];
        var sumR = new double[HueBuckets];
        var sumG = new double[HueBuckets];
        var sumB = new double[HueBuckets];
        var opaque = 0;
        var colorful = 0;
        for (var y = 0; y < bitmap.Height; y += step)
        {
            for (var x = 0; x < bitmap.Width; x += step)
            {
                var c = bitmap.GetPixel(x, y);
                if (c.Alpha < 128)
                {
                    continue;
                }
                opaque++;
                var (h, s, l) = ToHsl(c.Red, c.Green, c.Blue);
                if (s < MinSaturation || l < MinLightness || l > MaxLightness)
                {
                    continue;
                }
                colorful++;
                var b = (int)(h / 360 * HueBuckets) % HueBuckets;
                var w = s * (1 - Math.Abs(2 * l - 1));
                weight[b] += w;
                sumR[b] += c.Red * w;
                sumG[b] += c.Green * w;
                sumB[b] += c.Blue * w;
            }
        }
        if (opaque == 0 || colorful < opaque * MinColorfulShare)
        {
            return null;
        }
        var best = -1;
        var bestScore = 0.0;
        for (var b = 0; b < HueBuckets; b++)
        {
            var score = weight[b] + weight[(b + 1) % HueBuckets] + weight[(b + HueBuckets - 1) % HueBuckets];
            if (score > bestScore)
            {
                bestScore = score;
                best = b;
            }
        }
        if (best < 0)
        {
            return null;
        }
        double r = 0, g = 0, bl = 0, total = 0;
        foreach (var b in new[] { best, (best + 1) % HueBuckets, (best + HueBuckets - 1) % HueBuckets })
        {
            r += sumR[b];
            g += sumG[b];
            bl += sumB[b];
            total += weight[b];
        }
        return total <= 0 ? null : Hex((byte)Math.Round(r / total), (byte)Math.Round(g / total), (byte)Math.Round(bl / total));
    }

    /// <summary>
    /// The color with its lightness moved, keeping hue and saturation, until it reaches
    /// <see cref="MinContrast"/> against the page background of the theme. Null for input that is not #rrggbb.
    /// </summary>
    public static string? ForTheme(string? hex, bool dark)
    {
        if (!TryParse(hex, out var r, out var g, out var b))
        {
            return null;
        }
        var background = dark ? DarkBackground : LightBackground;
        var (h, s, l) = ToHsl(r, g, b);
        var direction = dark ? 0.01 : -0.01;
        while (Contrast(Luminance(r, g, b), background) < MinContrast && l is > 0 and < 1)
        {
            l = Math.Clamp(l + direction, 0, 1);
            (r, g, b) = FromHsl(h, s, l);
        }
        return Hex(r, g, b);
    }

    /// <summary>
    /// CSS custom properties for a story source line: <c>--feed-l</c> and <c>--feed-d</c> for the light and
    /// dark theme. Null when there is no valid color.
    /// </summary>
    public static string? CssVariables(string? hex)
    {
        var light = ForTheme(hex, dark: false);
        var dark = ForTheme(hex, dark: true);
        return light is null || dark is null ? null : $"--feed-l:{light};--feed-d:{dark}";
    }

    /// <summary>A vivid color of the given hue (degrees) as #rrggbb. Used for colors that are assigned, not taken from an image.</summary>
    public static string FromHue(double hue)
    {
        var (r, g, b) = FromHsl(((hue % 360) + 360) % 360, 0.65, 0.5);
        return Hex(r, g, b);
    }

    public static double Contrast(string foregroundHex, bool dark) =>
        TryParse(foregroundHex, out var r, out var g, out var b)
            ? Contrast(Luminance(r, g, b), dark ? DarkBackground : LightBackground)
            : 0;

    private static double Contrast(double a, double b) =>
        (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);

    private static double Luminance(byte r, byte g, byte b)
    {
        static double Channel(byte v)
        {
            var c = v / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
    }

    private static bool TryParse(string? hex, out byte r, out byte g, out byte b)
    {
        r = g = b = 0;
        if (hex is null || !HexPattern().IsMatch(hex))
        {
            return false;
        }
        r = Convert.ToByte(hex.Substring(1, 2), 16);
        g = Convert.ToByte(hex.Substring(3, 2), 16);
        b = Convert.ToByte(hex.Substring(5, 2), 16);
        return true;
    }

    private static string Hex(byte r, byte g, byte b) => $"#{r:x2}{g:x2}{b:x2}";

    private static (double H, double S, double L) ToHsl(byte rb, byte gb, byte bb)
    {
        double r = rb / 255.0, g = gb / 255.0, b = bb / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        if (max == min)
        {
            return (0, 0, l);
        }
        var d = max - min;
        var s = l > 0.5 ? d / (2 - max - min) : d / (max + min);
        double h;
        if (max == r)
        {
            h = (g - b) / d + (g < b ? 6 : 0);
        }
        else if (max == g)
        {
            h = (b - r) / d + 2;
        }
        else
        {
            h = (r - g) / d + 4;
        }
        return (h * 60, s, l);
    }

    private static (byte R, byte G, byte B) FromHsl(double h, double s, double l)
    {
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        return ((byte)Math.Round((r + m) * 255), (byte)Math.Round((g + m) * 255), (byte)Math.Round((b + m) * 255));
    }
}