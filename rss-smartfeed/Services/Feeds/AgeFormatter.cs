using System.Globalization;

namespace RssSmartfeed.Services.Feeds;

public static class AgeFormatter
{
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
