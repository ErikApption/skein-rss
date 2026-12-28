using System.Text;
using SkeinRss.Services.Feeds;

namespace SkeinRss.Services.Tagging;

/// <summary>Gives every tag its own color without a list of colors to maintain.</summary>
public static class TagColors
{
    /// <summary>Where the first topic's hue sits on the color wheel, in degrees. 25 is orange.</summary>
    private const double FirstHue = 25;

    /// <summary>
    /// 360 / φ². Stepping by it puts every next hue in the largest gap left by the ones before, so topics near each
    /// other in the list never look alike, however long the list is.
    /// </summary>
    internal const double GoldenAngle = 137.50776405003785;

    /// <summary>
    /// A topic's color as #rrggbb: its position in the catalog stepped around the color wheel by the golden angle.
    /// A topic the catalog does not know gets a hue from its name. Case is ignored.
    /// </summary>
    public static string ForTopic(string topic, ITopicCatalog catalog) => AccentColors.FromHue(TopicHue(topic, catalog));

    /// <summary>A place's color as #rrggbb, from a hash of its name. The same place always gets the same color.</summary>
    public static string ForPlace(string place) => AccentColors.FromHue(HashedHue(place));

    /// <summary>
    /// CSS custom properties for a tag chip: <c>--tag-l</c> and <c>--tag-d</c>, the color adjusted to read as text
    /// on the light and the dark theme. Null when the color is not #rrggbb.
    /// </summary>
    public static string? CssVariables(string hex)
    {
        var light = AccentColors.ForTheme(hex, dark: false);
        var dark = AccentColors.ForTheme(hex, dark: true);
        return light is null || dark is null ? null : $"--tag-l:{light};--tag-d:{dark}";
    }

    internal static double TopicHue(string topic, ITopicCatalog catalog) =>
        catalog.IndexOf(topic) is >= 0 and var index ? (FirstHue + index * GoldenAngle) % 360 : HashedHue(topic);

    /// <summary>FNV-1a over the lower-cased name, so the hue does not depend on the runtime's string hashing, which changes per process.</summary>
    internal static double HashedHue(string name) =>
        Encoding.UTF8.GetBytes(name.Trim().ToLowerInvariant())
            .Aggregate(2166136261u, (hash, b) => (hash ^ b) * 16777619u) % 360;
}
