using System.Globalization;

namespace SkeinRss.Reader;

public static class AgeFormatter
{
    /// <summary>The tile with its ages (own and its other sources) as of <paramref name="now"/>. The same tile when nothing changed.</summary>
    public static StoryTile Refresh(StoryTile tile, DateTimeOffset now)
    {
        var age = FormatAge(now - tile.Published);
        var alternates = tile.Alternates.Select(a => Refresh(a, now)).ToList();
        return age == tile.Age && alternates.Zip(tile.Alternates, ReferenceEquals).All(same => same)
            ? tile
            : tile with { Age = age, Alternates = alternates };
    }

    private static ArticleItem Refresh(ArticleItem item, DateTimeOffset now)
    {
        var age = FormatAge(now - item.Published);
        return age == item.Age ? item : item with { Age = age };
    }

    /// <summary>Formats how long ago something happened as 5m, 3h or 2d.</summary>
    public static string FormatAge(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        if (span.TotalMinutes < 60)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Max(1, (int)span.TotalMinutes)}m");
        }

        return span.TotalHours < 24
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}h")
            : string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalDays}d");
    }
}
