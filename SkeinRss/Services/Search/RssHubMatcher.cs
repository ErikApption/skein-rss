using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using SkeinRss.Options;

namespace SkeinRss.Services.Search;

/// <summary>A feed that RSSHub can generate for a page.</summary>
/// <param name="FeedUrl">The address on the configured RSSHub instance.</param>
/// <param name="Title">Site and route name, for example "GitHub - User Activities".</param>
/// <param name="Route">The RSSHub route, for example /github/activity/user.</param>
/// <param name="Website">The page the user entered.</param>
public record RssHubMatch(string FeedUrl, string Title, string Route, string Website);

public interface IRssHubMatcher
{
    /// <summary>
    /// The RSSHub feeds for a page address. Empty when the text is not an address, nothing matches, or the route patterns
    /// cannot be loaded: RSSHub is a bonus, so it never fails a search.
    /// </summary>
    Task<IReadOnlyList<RssHubMatch>> MatchAsync(string query, CancellationToken ct);
}

/// <summary>
/// Finds RSSHub routes for a page address, using the route patterns RSSHub publishes for its browser extension
/// ("radar rules") from the configured instance (/api/radar/rules). The patterns are downloaded once and kept in memory.
/// </summary>
public sealed class RssHubMatcher(
    HttpClient http,
    IMemoryCache cache,
    IOptions<FeedsOptions> options,
    ILogger<RssHubMatcher> logger) : IRssHubMatcher
{
    public const string HttpClientName = "rsshub";

    /// <summary>Broad patterns such as /:user match almost any page, so only the most specific routes are offered.</summary>
    private const int MaxMatches = 6;

    private const string IndexKey = "rsshub:radar";
    private const string FailedKey = "rsshub:radar:failed";
    private static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(5);

    /// <summary>One download at a time. The matcher is created per request, so the gate is shared.</summary>
    private static readonly SemaphoreSlim DownloadGate = new(1, 1);

    private readonly FeedsOptions _options = options.Value;

    public async Task<IReadOnlyList<RssHubMatch>> MatchAsync(string query, CancellationToken ct)
    {
        if (!TryParsePage(query, out var page) || !TryGetInstance(out var instance))
        {
            return [];
        }

        var index = await GetIndexAsync(instance, ct);
        return index is null
            ? []
            : RadarRules.Find(index, page)
                .Select(m => new RssHubMatch(instance + m.Route, Title(m.Rule), m.Route, page.AbsoluteUri))
                .DistinctBy(m => m.FeedUrl)
                .Take(MaxMatches)
                .ToList();
    }

    /// <summary>Accepts "https://github.com/user" and "github.com/user". Plain words are not addresses.</summary>
    internal static bool TryParsePage(string query, out Uri page)
    {
        var text = query.Trim();
        var candidate = text.Contains("://", StringComparison.Ordinal) ? text : "https://" + text;
        page = null!;
        if (text.Length == 0 || text.Any(char.IsWhiteSpace) || !Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (uri.Scheme is not ("http" or "https") || !uri.Host.Contains('.'))
        {
            return false;
        }

        page = uri;
        return true;
    }

    private bool TryGetInstance(out string instance)
    {
        var configured = _options.RssHubUrl?.Trim() ?? "";
        var valid = Uri.TryCreate(configured, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";
        instance = valid ? configured.TrimEnd('/') : "";
        return valid;
    }

    private static string Title(RadarRule rule) =>
        string.IsNullOrWhiteSpace(rule.Site) ? rule.Title : $"{rule.Site} - {rule.Title}";

    private async Task<RadarIndex?> GetIndexAsync(string instance, CancellationToken ct)
    {
        if (TryGetCached(out var cached))
        {
            return cached;
        }

        await DownloadGate.WaitAsync(ct);
        try
        {
            // Another search may have finished the download while this one waited.
            return TryGetCached(out cached) ? cached : await DownloadAsync(instance + "/api/radar/rules", ct);
        }
        finally
        {
            DownloadGate.Release();
        }
    }

    /// <summary>True when the answer is known: the patterns, or null after a recent failed download.</summary>
    private bool TryGetCached(out RadarIndex? index)
    {
        if (cache.TryGetValue(IndexKey, out index) && index is not null)
        {
            return true;
        }

        index = null;
        return cache.TryGetValue(FailedKey, out _);
    }

    private async Task<RadarIndex?> DownloadAsync(string url, CancellationToken ct)
    {
        try
        {
            await using var stream = await http.GetStreamAsync(url, ct);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            var index = RadarRules.Parse(document.RootElement);
            cache.Set(IndexKey, index, _options.RssHubRulesCacheTtl);
            return index;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested
            && ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or UriFormatException)
        {
            logger.LogWarning(ex, "Could not load the RSSHub route patterns from {Url}.", url);
            cache.Set(FailedKey, true, RetryAfterFailure);
            return null;
        }
    }
}

/// <summary>One RSSHub route pattern: the pages it applies to and the route it produces.</summary>
internal sealed record RadarRule(string Site, string Title, IReadOnlyList<string> Sources, string Target);

/// <summary>Rules by registrable domain, then by subdomain ("." for none).</summary>
internal sealed record RadarIndex(IReadOnlyDictionary<string, RadarDomain> Domains);

internal sealed record RadarDomain(string Name, IReadOnlyDictionary<string, RadarRule[]> BySubdomain);

/// <summary>A rule that fits a page, with the route it gives and how specific the pattern was.</summary>
internal sealed record RadarMatch(RadarRule Rule, string Route, int Specificity);

/// <summary>Reads and applies the RSSHub radar rules (https://docs.rsshub.app/joinus/quick-start#write-radar-rules).</summary>
internal static partial class RadarRules
{
    public static RadarIndex Parse(JsonElement root) =>
        new(root.EnumerateObject().ToDictionary(d => d.Name, d => ParseDomain(d.Value), StringComparer.OrdinalIgnoreCase));

    private static RadarDomain ParseDomain(JsonElement domain)
    {
        var name = domain.TryGetProperty("_name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
        return new RadarDomain(
            name,
            domain.EnumerateObject()
                .Where(p => p.Value.ValueKind == JsonValueKind.Array)
                .ToDictionary(
                    p => p.Name,
                    p => p.Value.EnumerateArray().Select(r => ParseRule(name, r)).OfType<RadarRule>().ToArray(),
                    StringComparer.OrdinalIgnoreCase));
    }

    private static RadarRule? ParseRule(string site, JsonElement rule)
    {
        var title = Text(rule, "title");
        var target = Text(rule, "target");
        var sources = rule.TryGetProperty("source", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToArray()
            : [];
        return target is null || sources.Length == 0 ? null : new RadarRule(site, title ?? target, sources, target);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The routes that fit the page, most specific first.</summary>
    public static IReadOnlyList<RadarMatch> Find(RadarIndex index, Uri page) =>
        DomainCandidates(page.Host.ToLowerInvariant())
            .Where(c => index.Domains.ContainsKey(c.Domain))
            .SelectMany(c => RulesFor(index.Domains[c.Domain], c.Subdomain))
            .Select(rule => Apply(rule, page))
            .OfType<RadarMatch>()
            .OrderByDescending(m => m.Specificity)
            .ToList();

    /// <summary>
    /// Every way to split a host into subdomain and domain, for example news.bbc.co.uk gives (news, bbc.co.uk) and
    /// (news.bbc, co.uk). There is no public suffix list here: the index tells which split is a real domain.
    /// </summary>
    private static IEnumerable<(string Domain, string Subdomain)> DomainCandidates(string host)
    {
        var labels = host.Split('.');
        return Enumerable.Range(0, Math.Max(labels.Length - 1, 0))
            .Select(i => (string.Join('.', labels[i..]), string.Join('.', labels[..i])));
    }

    /// <summary>A bare domain and its www host are the same site.</summary>
    private static IEnumerable<RadarRule> RulesFor(RadarDomain domain, string subdomain) =>
        (subdomain is "" or "www" ? new[] { ".", "www" } : [subdomain])
            .Where(domain.BySubdomain.ContainsKey)
            .SelectMany(key => domain.BySubdomain[key]);

    private static RadarMatch? Apply(RadarRule rule, Uri page) =>
        rule.Sources
            .Select(source => SourcePattern.Parse(source).Match(page))
            .OfType<SourceMatch>()
            .OrderByDescending(m => m.Specificity)
            .Select(m => (Route: Fill(rule.Target, m.Values), m.Specificity))
            .Where(r => r.Route is not null)
            .Select(r => new RadarMatch(rule, r.Route!, r.Specificity))
            .FirstOrDefault();

    /// <summary>
    /// Puts the values in the target, for example /github/activity/:user. An optional parameter (:id?) without a value
    /// is left out with its slash. A required one without a value means the rule does not fit: null.
    /// </summary>
    internal static string? Fill(string target, IReadOnlyDictionary<string, string> values)
    {
        var parameters = TargetParameter().Matches(target);
        var missing = parameters.Any(m => !m.Groups[4].Success && !values.ContainsKey(m.Groups[2].Value));
        return missing
            ? null
            : TargetParameter().Replace(target, m =>
                values.TryGetValue(m.Groups[2].Value, out var value) ? m.Groups[1].Value + value : "");
    }

    /// <summary>"/:user" or "/user/:id?" or "/:id{.+}?" in a target: slash, name, custom pattern, optional mark.</summary>
    [GeneratedRegex(@"(/?):(\w+)(\{[^}]*\})?(\?)?")]
    private static partial Regex TargetParameter();
}

/// <param name="Values">What the page address gave for each named parameter.</param>
/// <param name="Specificity">How much of the pattern is fixed text. Longer means a narrower pattern.</param>
internal sealed record SourceMatch(IReadOnlyDictionary<string, string> Values, int Specificity);

/// <summary>
/// A "source" of a radar rule: a path such as /:user/:repo/issues, with optional parameters (:id?), wildcards
/// (/*path) and required query values (/news/?classid=24).
/// </summary>
internal sealed partial class SourcePattern
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private readonly Regex _path;
    private readonly IReadOnlyList<string> _names;
    private readonly IReadOnlyList<KeyValuePair<string, string>> _query;
    private readonly int _specificity;

    private SourcePattern(Regex path, IReadOnlyList<string> names, IReadOnlyList<KeyValuePair<string, string>> query, int specificity)
    {
        _path = path;
        _names = names;
        _query = query;
        _specificity = specificity;
    }

    public static SourcePattern Parse(string source)
    {
        var queryAt = QuerySeparator().Match(source);
        var path = queryAt.Success ? source[..queryAt.Index] : source;
        var query = queryAt.Success ? source[(queryAt.Index + 1)..] : "";

        var tokens = PathToken().Matches(path).ToList();
        var pieces = tokens.Select((m, i) => (Literal: path[(i == 0 ? 0 : tokens[i - 1].Index + tokens[i - 1].Length)..m.Index], Token: m)).ToList();
        var tail = path[(tokens.Count == 0 ? 0 : tokens[^1].Index + tokens[^1].Length)..];

        var pattern = "^" + string.Concat(pieces.Select(p => Regex.Escape(p.Literal) + TokenPattern(p.Token))) + Regex.Escape(tail) + "/?$";
        var names = tokens.Select(m => m.Groups[2].Success ? m.Groups[2].Value : m.Groups[5].Value).ToList();
        var specificity = pieces.Sum(p => p.Literal.Length) + tail.Length;

        return new SourcePattern(
            new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout),
            names,
            ParseQuery(query),
            specificity);
    }

    /// <summary>The captured values, or null when the address does not fit the pattern.</summary>
    public SourceMatch? Match(Uri page)
    {
        var match = _path.Match(page.AbsolutePath);
        if (!match.Success)
        {
            return null;
        }

        var actual = QueryHelpers.ParseQuery(page.Query);
        var queryFits = _query.All(q => QueryFits(q, actual));
        if (!queryFits)
        {
            return null;
        }

        var fromPath = _names
            .Select((name, i) => (Name: name, Value: match.Groups[i + 1]))
            .Where(x => x.Name.Length > 0 && x.Value.Success && x.Value.Length > 0)
            .Select(x => (x.Name, Value: x.Value.Value));
        var fromQuery = _query
            .Where(q => q.Value.StartsWith(':'))
            .Select(q => (Name: q.Value[1..], Value: actual.TryGetValue(q.Key, out var v) ? Uri.EscapeDataString(v.ToString()) : ""))
            .Where(x => x.Value.Length > 0);

        var values = fromPath.Concat(fromQuery)
            .GroupBy(x => x.Name)
            .ToDictionary(g => g.Key, g => g.First().Value);
        return new SourceMatch(values, _specificity + _query.Count(q => !q.Value.StartsWith(':')));
    }

    private static bool QueryFits(KeyValuePair<string, string> expected, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> actual) =>
        actual.TryGetValue(expected.Key, out var values)
        && (expected.Value.StartsWith(':') || values.Contains(expected.Value));

    private static IReadOnlyList<KeyValuePair<string, string>> ParseQuery(string query) =>
        query.Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(pair => pair.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .Select(parts => KeyValuePair.Create(Uri.UnescapeDataString(parts[0]), Uri.UnescapeDataString(parts[1])))
            .ToList();

    /// <summary>One capture group for each token, so group i + 1 belongs to name i.</summary>
    private static string TokenPattern(Match token)
    {
        if (!token.Groups[2].Success)
        {
            return "(.*)"; // a wildcard: *name, or * alone
        }

        var value = token.Groups[3].Success ? ".+" : "[^/]+";
        var hasSlash = token.Groups[1].Success;
        var optional = token.Groups[4].Success;
        return (hasSlash, optional) switch
        {
            (true, true) => $"(?:/({value}))?",
            (true, false) => $"/({value})",
            (false, true) => $"({value})?",
            _ => $"({value})",
        };
    }

    /// <summary>The "?" that starts a query: followed by name=, unlike the "?" that marks an optional parameter.</summary>
    [GeneratedRegex(@"\?(?=[\w.%-]+=)")]
    private static partial Regex QuerySeparator();

    /// <summary>A parameter (/:name, /:name?, /:name{.+}) or a wildcard (*name, *). Groups: slash, name, custom, optional, wildcard name.</summary>
    [GeneratedRegex(@"(/)?:(\w+)(\{[^}]*\})?(\?)?|\*(\w*)")]
    private static partial Regex PathToken();
}
