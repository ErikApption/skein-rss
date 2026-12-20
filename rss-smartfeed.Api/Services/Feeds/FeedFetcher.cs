using System.Net;
using System.ServiceModel.Syndication;
using System.Text.RegularExpressions;
using System.Xml;
using Microsoft.Extensions.Options;
using RssSmartfeed.Api.Options;

namespace RssSmartfeed.Api.Services.Feeds;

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
            FindImage(item, fullContent, link is null ? baseUri : new Uri(link)),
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

    private static string? FindImage(SyndicationItem item, string? html, Uri baseUri)
    {
        // media:thumbnail and media:content (Media RSS)
        foreach (var ext in item.ElementExtensions)
        {
            if (ext.OuterNamespace != "http://search.yahoo.com/mrss/")
            {
                continue;
            }

            if (ext.OuterName is not ("thumbnail" or "content"))
            {
                continue;
            }

            using var reader = ext.GetReader();
            var url = reader.GetAttribute("url");
            var type = reader.GetAttribute("type");
            var medium = reader.GetAttribute("medium");
            var isImage = ext.OuterName == "thumbnail"
                || medium == "image"
                || (type?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false)
                || (type is null && medium is null);
            var resolved = isImage ? Resolve(url, baseUri) : null;
            if (resolved is not null)
            {
                return resolved;
            }
        }

        // <enclosure type="image/..."> is surfaced as a link with rel="enclosure".
        foreach (var l in item.Links.Where(l => l.RelationshipType == "enclosure"))
        {
            if (l.MediaType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ?? false)
            {
                var resolved = Resolve(l.Uri.OriginalString, baseUri);
                if (resolved is not null)
                {
                    return resolved;
                }
            }
        }

        // First <img> in the content.
        if (!string.IsNullOrEmpty(html))
        {
            var match = ImgSrc().Match(html);
            if (match.Success)
            {
                return Resolve(WebUtility.HtmlDecode(match.Groups[1].Value), baseUri);
            }
        }

        return null;
    }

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
        var m = Regex.Match(tag, $@"\b{name}\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.IgnoreCase);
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

    [GeneratedRegex(@"<img\b[^>]*?\bsrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex ImgSrc();

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex LinkTag();
}
