using System.Net;
using Microsoft.Extensions.Options;
using SkeinRss.Options;

namespace SkeinRss.Services.Feeds;

/// <param name="Final">
/// False when the icon could not be fetched (network error, server error). The caller should try again
/// later. True when the answer is settled: a color, or null for an icon without one.
/// </param>
public record AccentResult(bool Final, string? Color);

public interface IAccentColorService
{
    /// <summary>Downloads the icon and finds its main color.</summary>
    Task<AccentResult> ComputeAsync(string iconUrl, CancellationToken ct);
}

/// <summary>Fetches icons through the same guarded HTTP client as feeds, so private addresses stay off limits.</summary>
public sealed class AccentColorService(
    IHttpClientFactory clients,
    IOptions<FeedsOptions> options,
    ILogger<AccentColorService> logger) : IAccentColorService
{
    private const int MaxIconBytes = 1024 * 1024;

    public async Task<AccentResult> ComputeAsync(string iconUrl, CancellationToken ct)
    {
        if (!Uri.TryCreate(iconUrl, UriKind.Absolute, out var uri) || !NetworkGuard.IsAllowedUri(uri))
        {
            return new AccentResult(true, null);
        }
        byte[] body;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.FetchTimeoutSeconds));
        try
        {
            var http = clients.CreateClient(FeedFetcher.HttpClientName);
            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return new AccentResult(true, null);
            }
            if (!response.IsSuccessStatusCode)
            {
                return new AccentResult(false, null);
            }
            if (response.Content.Headers.ContentLength > MaxIconBytes)
            {
                return new AccentResult(true, null);
            }
            await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxIconBytes)
                {
                    return new AccentResult(true, null);
                }
            }
            body = buffer.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogDebug("Icon {Url} could not be fetched: {Message}", iconUrl, ex.Message);
            return new AccentResult(false, null);
        }
        try
        {
            return new AccentResult(true, AccentColors.Extract(body));
        }
        catch (Exception ex)
        {
            // A format the decoder cannot read is a settled answer, not something to retry.
            logger.LogDebug("Icon {Url} could not be decoded: {Message}", iconUrl, ex.Message);
            return new AccentResult(true, null);
        }
    }
}