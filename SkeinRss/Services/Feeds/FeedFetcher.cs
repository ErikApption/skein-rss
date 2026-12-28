using System.Net;
using System.ServiceModel.Syndication;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Extensions.Options;
using SkeinRss.Options;

namespace SkeinRss.Services.Feeds;

public record ParsedItem(
    string Guid,
    string Title,
    string? Link,
    string Summary,
    bool SummaryIsHtml,
    string? Author,
    string? ImageUrl,
    DateTime PublishedUtc);

public record ParsedFeed(string Title, string? SiteUrl, string? IconUrl, IReadOnlyList<ParsedItem> Items);

/// <param name="NotModified">True when the server answered 304 and nothing was parsed.</param>
public record FetchResult(bool NotModified, ParsedFeed? Feed, string? ETag, string? LastModified);

public record DiscoveryResult(string FeedUrl, ParsedFeed Feed);

public class FeedFetchException(string message, Exception? inner = null) : Exception(message, inner);

public interface IFeedFetcher
{
    Task<FetchResult> FetchAsync(string url, string? etag, string? lastModified, CancellationToken ct);

    /// <summary>Resolves a feed URL, or a web page that advertises a feed, to a feed.</summary>
    Task<DiscoveryResult> DiscoverAsync(string url, CancellationToken ct);

    /// <summary>
    /// Reads the article page and returns its preview image (Open Graph or Twitter card), for items whose feed
    /// entry has none. Returns null when the page has no image or cannot be read.
    /// </summary>
    Task<string?> FindPageImageAsync(string pageUrl, CancellationToken ct);
}

public sealed partial class FeedFetcher(
    HttpClient http,
    ISummaryProcessor summaries,
    IOptions<FeedsOptions> options,
    TimeProvider time) : IFeedFetcher
{
    public const string HttpClientName = "feeds";

    private readonly FeedsOptions _options = options.Value;

    public async Task<FetchResult> FetchAsync(string url, string? etag, string? lastModified, CancellationToken ct)
    {
        var raw = await GetAsync(url, etag, lastModified, ct);
        if (raw.NotModified)
        {
            return new FetchResult(true, null, etag, lastModified);
        }

        var feed = Parse(raw.Body, raw.FinalUri)
            ?? throw new FeedFetchException("The response is not a valid RSS or Atom feed.");
        return new FetchResult(false, feed, raw.ETag, raw.LastModified);
    }

    public async Task<DiscoveryResult> DiscoverAsync(string url, CancellationToken ct)
    {
        var raw = await GetAsync(url, null, null, ct);
        var feed = Parse(raw.Body, raw.FinalUri);
        if (feed is not null)
        {
            return new DiscoveryResult(raw.FinalUri.AbsoluteUri, feed);
        }

        // Not a feed: look for <link rel="alternate" type="application/rss+xml" href="...">.
        var html = System.Text.Encoding.UTF8.GetString(raw.Body);
        foreach (var candidate in FindAlternateLinks(html, raw.FinalUri))
        {
            try
            {
                var inner = await GetAsync(candidate.AbsoluteUri, null, null, ct);
                var parsed = Parse(inner.Body, inner.FinalUri);
                if (parsed is not null)
                {
                    return new DiscoveryResult(inner.FinalUri.AbsoluteUri, parsed);
                }
            }
            catch (FeedFetchException)
            {
                // Try the next candidate.
            }
        }

        throw new FeedFetchException("No RSS or Atom feed was found at this address.");
    }

    public async Task<string?> FindPageImageAsync(string pageUrl, CancellationToken ct)
    {
        try
        {
            var raw = await GetAsync(pageUrl, null, null, ct);
            return FindPageImage(System.Text.Encoding.UTF8.GetString(raw.Body), raw.FinalUri);
        }
        catch (FeedFetchException)
        {
            return null;
        }
    }

    /// <summary>The preview image a page declares in its meta tags, or null.</summary>
    internal static string? FindPageImage(string html, Uri baseUri) =>
        MetaTags().Matches(html)
            .Select(m => m.Value)
            .Where(tag => PageImageKeys.Contains((Attribute(tag, "property") ?? Attribute(tag, "name"))?.Trim().ToLowerInvariant() ?? ""))
            .OrderBy(tag => PageImageKeys.IndexOf((Attribute(tag, "property") ?? Attribute(tag, "name"))!.Trim().ToLowerInvariant()))
            .Select(tag => Resolve(WebUtility.HtmlDecode(Attribute(tag, "content") ?? ""), baseUri))
            .FirstOrDefault(u => u is not null);

    /// <summary>The meta names that carry a preview image, best first.</summary>
    private static readonly List<string> PageImageKeys =
        ["og:image", "og:image:secure_url", "og:image:url", "twitter:image", "twitter:image:src"];

    private record RawResponse(bool NotModified, byte[] Body, Uri FinalUri, string? ETag, string? LastModified);

    private async Task<RawResponse> GetAsync(string url, string? etag, string? lastModified, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !NetworkGuard.IsAllowedUri(uri))
        {
            throw new FeedFetchException("Only absolute http and https URLs are supported.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.TryAddWithoutValidation("Accept",
            "application/rss+xml, application/atom+xml, application/xml;q=0.9, text/xml;q=0.9, text/html;q=0.5, */*;q=0.1");
        if (!string.IsNullOrEmpty(etag))
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", etag);
        }

        if (!string.IsNullOrEmpty(lastModified))
        {
            request.Headers.TryAddWithoutValidation("If-Modified-Since", lastModified);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(_options.FetchTimeoutSeconds));

        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode == HttpStatusCode.NotModified)
            {
                return new RawResponse(true, [], uri, etag, lastModified);
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new FeedFetchException($"The server answered {(int)response.StatusCode} {response.ReasonPhrase}.");
            }

            if (response.Content.Headers.ContentLength > _options.MaxResponseBytes)
            {
                throw new FeedFetchException("The response is too large.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                if (buffer.Length + read > _options.MaxResponseBytes)
                {
                    throw new FeedFetchException("The response is too large.");
                }

                buffer.Write(chunk, 0, read);
            }

            return new RawResponse(
                false,
                buffer.ToArray(),
                response.RequestMessage?.RequestUri ?? uri,
                response.Headers.ETag?.ToString(),
                response.Content.Headers.LastModified?.ToString("R"));
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new FeedFetchException("The request timed out.");
        }
        catch (HttpRequestException ex)
        {
            throw new FeedFetchException($"The request failed: {ex.Message}", ex);
        }
    }

    /// <summary>Parses RSS 2.0 or Atom 1.0. Returns null when the content is not a feed.</summary>
    internal ParsedFeed? Parse(byte[] body, Uri baseUri)
    {
        SyndicationFeed feed;
        try
        {
            using var stream = new MemoryStream(body);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersFromEntities = 0,
                MaxCharactersInDocument = _options.MaxResponseBytes,
            });
            feed = SyndicationFeed.Load(reader);
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException)
        {
            return null;
        }

        var now = time.GetUtcNow().UtcDateTime;
        var items = new Dictionary<string, ParsedItem>();
        foreach (var item in feed.Items)
        {
            var parsed = ToItem(item, baseUri, now);
            items.TryAdd(parsed.Guid, parsed);
        }

        var siteUrl = feed.Links
            .Where(l => l.RelationshipType is null or "alternate")
            .Select(l => Resolve(l.Uri.OriginalString, baseUri))
            .FirstOrDefault(u => u is not null);

        return new ParsedFeed(
            feed.Title?.Text?.Trim() ?? baseUri.Host,
            siteUrl,
            feed.ImageUrl is null ? null : Resolve(feed.ImageUrl.OriginalString, baseUri),
            items.Values
                .OrderByDescending(i => i.PublishedUtc)
                .Take(_options.MaxItemsPerFeed)
                .ToList());
    }

    private ParsedItem ToItem(SyndicationItem item, Uri baseUri, DateTime now)
    {
        var link = item.Links
            .Where(l => l.RelationshipType is null or "alternate")
            .Select(l => Resolve(l.Uri.OriginalString, baseUri))
            .FirstOrDefault(u => u is not null);

        var title = WebUtility.HtmlDecode(item.Title?.Text ?? "").Trim();

        var summaryContent = item.Summary ?? item.Content as TextSyndicationContent;
        var rawSummary = summaryContent?.Text;
        var fullContent = (item.Content as TextSyndicationContent)?.Text ?? rawSummary;
        // RSS declares description as "text" but publishers routinely put HTML in it, so always parse as HTML.
        var (summary, isHtml) = summaries.Process(rawSummary ?? fullContent);

        var published = item.PublishDate != default
            ? item.PublishDate.UtcDateTime
            : item.LastUpdatedTime != default ? item.LastUpdatedTime.UtcDateTime : now;
        if (published > now)
        {
            published = now;
        }

        var guid = !string.IsNullOrWhiteSpace(item.Id) ? item.Id.Trim() : link ?? $"{title}|{published:O}";
        if (guid.Length > 500)
        {
            guid = guid[..500];
        }

        return new ParsedItem(
            guid,
            title.Length > 500 ? title[..500] : title,
            link,
            summary,
            isHtml,
            ReadAuthor(item),
            FindImage(item, [fullContent, rawSummary, ReadContentEncoded(item)], link is null ? baseUri : new Uri(link)),
            published);
    }

    private static string? ReadAuthor(SyndicationItem item)
    {
        var author = item.Authors.Select(a => a.Name ?? a.Email).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n));
        if (author is null)
        {
            try
            {
                author = item.ElementExtensions
                    .ReadElementExtensions<string>("creator", "http://purl.org/dc/elements/1.1/")
                    .FirstOrDefault();
            }
            catch (XmlException)
            {
                // Ignore malformed extension content.
            }
        }

        author = author is null ? null : WebUtility.HtmlDecode(author).Trim();
        return string.IsNullOrEmpty(author) ? null : author.Length > 200 ? author[..200] : author;
    }

    /// <summary>The body of &lt;content:encoded&gt;, which RSS feeds use for the full article. Null when absent.</summary>
    private static string? ReadContentEncoded(SyndicationItem item)
    {
        try
        {
            return item.ElementExtensions
                .ReadElementExtensions<string>("encoded", "http://purl.org/rss/1.0/modules/content/")
                .FirstOrDefault();
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// The first usable image of an item. Order: Media RSS, image enclosure, then the images in the item's HTML
    /// (content, summary, content:encoded), skipping tracking pixels and placeholders.
    /// </summary>
    private static string? FindImage(SyndicationItem item, IEnumerable<string?> htmlSources, Uri baseUri) =>
        MediaImages(item, baseUri)
            .Concat(EnclosureImages(item, baseUri))
            .Concat(htmlSources.SelectMany(html => HtmlImages(html, baseUri)))
            .FirstOrDefault();

    /// <summary>media:thumbnail and media:content (Media RSS).</summary>
    private static IEnumerable<string> MediaImages(SyndicationItem item, Uri baseUri) =>
        item.ElementExtensions
            .Where(ext => ext.OuterNamespace == "http://search.yahoo.com/mrss/" && ext.OuterName is "thumbnail" or "content")
            .Select(ext => MediaImage(ext, baseUri))
            .OfType<string>();

    private static string? MediaImage(SyndicationElementExtension ext, Uri baseUri)
    {
        using var reader = ext.GetReader();
        var url = reader.GetAttribute("url");
        var type = reader.GetAttribute("type");
        var medium = reader.GetAttribute("medium");
        var isImage = ext.OuterName == "thumbnail"
            || medium == "image"
            || (type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false)
            || (type is null && medium is null);
        return isImage ? Resolve(url, baseUri) : null;
    }

    /// <summary>&lt;enclosure type="image/..."&gt; is surfaced as a link with rel="enclosure".</summary>
    private static IEnumerable<string> EnclosureImages(SyndicationItem item, Uri baseUri) =>
        item.Links
            .Where(l => l.RelationshipType == "enclosure" && (l.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false))
            .Select(l => Resolve(l.Uri.OriginalString, baseUri))
            .OfType<string>();

    /// <summary>The images in an HTML fragment, in document order.</summary>
    private static IEnumerable<string> HtmlImages(string? html, Uri baseUri) =>
        string.IsNullOrEmpty(html)
            ? []
            : ImgTag().Matches(html)
                .Select(m => m.Value)
                .Where(tag => !IsTrackingPixel(tag))
                .Select(tag => ImageCandidates(tag).Select(c => Resolve(WebUtility.HtmlDecode(c), baseUri)).FirstOrDefault(u => u is not null))
                .OfType<string>();

    /// <summary>
    /// The URLs an &lt;img&gt; may carry, best first. Lazy-loading attributes come before src because src is often
    /// a placeholder; an unusable one (such as a data: URI) is skipped by <see cref="Resolve"/>.
    /// </summary>
    private static IEnumerable<string> ImageCandidates(string tag) =>
        new[] { "data-src", "data-lazy-src", "data-original", "src" }
            .Select(name => Attribute(tag, name))
            .Append(FirstSrcSetUrl(Attribute(tag, "srcset") ?? Attribute(tag, "data-srcset")))
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v!);

    private static string? FirstSrcSetUrl(string? srcset) =>
        srcset?.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(entry => entry.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault())
            .FirstOrDefault();

    /// <summary>An image declared 0 or 1 pixel wide or high is a tracker, not a picture.</summary>
    private static bool IsTrackingPixel(string tag) =>
        new[] { "width", "height" }.Select(name => Attribute(tag, name)?.Trim()).Any(v => v is "0" or "1");

    private static IEnumerable<Uri> FindAlternateLinks(string html, Uri baseUri)
    {
        foreach (Match m in LinkTag().Matches(html))
        {
            var tag = m.Value;
            var rel = Attribute(tag, "rel");
            var type = Attribute(tag, "type");
            var href = Attribute(tag, "href");
            if (rel is null || type is null || href is null)
            {
                continue;
            }

            if (!rel.Contains("alternate", StringComparison.OrdinalIgnoreCase)
                || !(type.Contains("rss", StringComparison.OrdinalIgnoreCase)
                    || type.Contains("atom", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var resolved = Resolve(WebUtility.HtmlDecode(href), baseUri);
            if (resolved is not null)
            {
                yield return new Uri(resolved);
            }
        }
    }

    private static string? Attribute(string tag, string name)
    {
        var m = Regex.Match(tag, $@"(?<![\w:-]){name}\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase);
        return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : null;
    }

    /// <summary>Resolves a possibly relative URL. Only http and https results are returned.</summary>
    internal static string? Resolve(string? url, Uri baseUri)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        return Uri.TryCreate(baseUri, url.Trim(), out var uri) && NetworkGuard.IsAllowedUri(uri) && uri.AbsoluteUri.Length <= 2000
            ? uri.AbsoluteUri
            : null;
    }

    [GeneratedRegex(@"<img\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ImgTag();

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaTags();

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTag();
}
