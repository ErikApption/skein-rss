using System.Text;
using SkeinRss.Services.Feeds;

namespace SkeinRss.Services.Tagging;

/// <summary>Gives every tag its own color without a list of colors to maintain.</summary>
public static class TagColors
{
    /// <summary>Where the first tag's hue sits on the color wheel, in degrees. 25 is orange.</summary>
    private const double FirstHue = 25;

    /// <summary>
    /// The tag's color as #rrggbb. The tags of the model (<paramref name="known"/>) are spread evenly around the
    /// color wheel, so no two look alike. Any other tag gets a hue from a hash of its name. The same tag always
    /// gets the same color, whatever its case.
    /// </summary>
    public static string Hex(string tag, IReadOnlyList<string> known) => AccentColors.FromHue(Hue(tag, known));

    /// <summary>
    /// CSS custom properties for a tag chip: <c>--tag-l</c> and <c>--tag-d</c>, the color adjusted to read as text
    /// on the light and the dark theme. Null for an empty tag.
    /// </summary>
    public static string? CssVariables(string? tag, IReadOnlyList<string> known)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }
        var hex = Hex(tag, known);
        return $"--tag-l:{AccentColors.ForTheme(hex, dark: false)};--tag-d:{AccentColors.ForTheme(hex, dark: true)}";
    }

    internal static double Hue(string tag, IReadOnlyList<string> known) =>
        IndexOf(tag, known) is >= 0 and var index
            ? FirstHue + index * 360.0 / known.Count
            : HashedHue(tag);

    private static int IndexOf(string tag, IReadOnlyList<string> known) =>
        known.Select((name, index) => (name, index))
            .Where(x => string.Equals(x.name.Trim(), tag.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(x => x.index)
            .DefaultIfEmpty(-1)
            .First();

    /// <summary>FNV-1a over the lower-cased name, so the hue does not depend on the runtime's string hashing, which changes per process.</summary>
    private static double HashedHue(string tag) =>
        Encoding.UTF8.GetBytes(tag.Trim().ToLowerInvariant())
            .Aggregate(2166136261u, (hash, b) => (hash ^ b) * 16777619u) % 360;
}
