using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace RssSmartfeed.Services.Feeds;

public interface IFeedService
{
    ValueTask<IImmutableList<FeedItem>> GetItemsAsync(CancellationToken ct);
}

public sealed partial class FeedService(HttpClient http) : IFeedService
{
    private const string SampleFeedUrl = "https://www.windowscentral.com/feeds.xml";
    private const string SourceName = "Windows Central";
    private static readonly XNamespace Media = "http://search.yahoo.com/mrss/";

    public async ValueTask<IImmutableList<FeedItem>> GetItemsAsync(CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, SampleFeedUrl);
        request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (rss-smartfeed)");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var doc = await XDocument.LoadAsync(stream, LoadOptions.None, ct);

        var now = DateTimeOffset.Now;
        var parsed = doc.Descendants("item")
            .Select(i => (Item: i, Date: ParseDate((string?)i.Element("pubDate"))))
            .Where(x => x.Item.Element("link") is not null)
            .OrderByDescending(x => x.Date)
            .ToList();

        var result = ImmutableList.CreateBuilder<FeedItem>();
        DateOnly? previousDay = null;
        foreach (var (item, date) in parsed)
        {
            var local = date.ToLocalTime();
            var day = DateOnly.FromDateTime(local.DateTime);
            var image = (string?)item.Element(Media + "thumbnail")?.Attribute("url")
                ?? (string?)item.Element("enclosure")?.Attribute("url");

            result.Add(new FeedItem(
                Title: Clean((string?)item.Element("title")),
                Summary: Clean((string?)item.Element("description")),
                Source: SourceName,
                Link: new Uri(((string)item.Element("link")!).Trim()),
                ImageUrl: Uri.TryCreate(image, UriKind.Absolute, out var u) ? u : null,
                Published: date,
                DateHeader: local.ToString("MMM d, yyyy", CultureInfo.CurrentCulture),
                ShowDateHeader: previousDay != day,
                Age: FormatAge(now - date)));
            previousDay = day;
        }
        return result.ToImmutable();
    }

    private static DateTimeOffset ParseDate(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : DateTimeOffset.MinValue;

    private static string FormatAge(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;
        if (span.TotalMinutes < 60) return $"{Math.Max(1, (int)span.TotalMinutes)}m";
        if (span.TotalHours < 24) return $"{(int)span.TotalHours}h";
        return $"{(int)span.TotalDays}d";
    }

    private static string Clean(string? value) =>
        WhitespaceRegex().Replace(WebUtility.HtmlDecode(TagRegex().Replace(value ?? "", " ")), " ").Trim();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
