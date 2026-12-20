using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;
using RssSmartfeed.Api.Options;

namespace RssSmartfeed.Api.Services.Search;

public record FeedSearchHit(
    string FeedId,
    string FeedUrl,
    string Title,
    string Description,
    string Website,
    string IconUrl,
    IReadOnlyList<string> Topics,
    string Language,
    long Subscribers,
    double Velocity);

public class FeedSearchException(string message, Exception? inner = null) : Exception(message, inner);

public interface IFeedSearchProvider
{
    Task<IReadOnlyList<FeedSearchHit>> SearchAsync(string query, int count, CancellationToken ct);
}

/// <summary>Feedly's public (undocumented) feed search. Treated as best effort.</summary>
public sealed class FeedlySearchProvider(HttpClient http, IMemoryCache cache, IOptions<FeedsOptions> options)
    : IFeedSearchProvider
{
    public const string HttpClientName = "feedly";

    private readonly FeedsOptions _options = options.Value;

    public async Task<IReadOnlyList<FeedSearchHit>> SearchAsync(string query, int count, CancellationToken ct)
    {
        var key = $"feedly:{count}:{query.Trim().ToLowerInvariant()}";
        if (cache.TryGetValue(key, out IReadOnlyList<FeedSearchHit>? cached) && cached is not null)
        {
            return cached;
        }

        FeedlyResponse? body;
        try
        {
            var url = $"{_options.FeedlySearchUrl}?query={Uri.EscapeDataString(query.Trim())}&count={count}";
            body = await http.GetFromJsonAsync<FeedlyResponse>(url, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (ct.IsCancellationRequested)
            {
                throw;
            }

            throw new FeedSearchException("Feed search is currently unavailable.", ex);
        }

        var hits = (body?.Results ?? [])
            .Where(r => !string.IsNullOrWhiteSpace(r.FeedId) && r.Valid != false)
            .Select(r =>
            {
                var feedUrl = r.FeedId!.StartsWith("feed/", StringComparison.Ordinal) ? r.FeedId[5..] : r.FeedId;
                return new FeedSearchHit(
                    r.FeedId,
                    feedUrl,
                    r.Title ?? feedUrl,
                    r.Description ?? "",
                    r.Website ?? "",
                    r.IconUrl ?? "",
                    r.Topics ?? [],
                    r.Language ?? "",
                    r.Subscribers ?? 0,
                    r.Velocity ?? 0);
            })
            .ToList();

        cache.Set(key, (IReadOnlyList<FeedSearchHit>)hits, _options.SearchCacheTtl);
        return hits;
    }

    private sealed class FeedlyResponse
    {
        [JsonPropertyName("results")] public List<FeedlyResult>? Results { get; set; }
    }

    private sealed class FeedlyResult
    {
        [JsonPropertyName("feedId")] public string? FeedId { get; set; }
        [JsonPropertyName("title")] public string? Title { get; set; }
        [JsonPropertyName("description")] public string? Description { get; set; }
        [JsonPropertyName("website")] public string? Website { get; set; }
        [JsonPropertyName("iconUrl")] public string? IconUrl { get; set; }
        [JsonPropertyName("topics")] public List<string>? Topics { get; set; }
        [JsonPropertyName("language")] public string? Language { get; set; }
        [JsonPropertyName("subscribers")] public long? Subscribers { get; set; }
        [JsonPropertyName("velocity")] public double? Velocity { get; set; }
        [JsonPropertyName("valid")] public bool? Valid { get; set; }
    }
}
