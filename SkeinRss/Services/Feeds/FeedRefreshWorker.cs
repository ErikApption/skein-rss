using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkeinRss.Data;
using SkeinRss.Options;

namespace SkeinRss.Services.Feeds;

/// <summary>
/// Refreshes every followed feed in the background, so new items reach open pages without a reload.
/// Feeds still fresh (younger than <see cref="FeedsOptions.CacheTtl"/>) are skipped without a request.
/// </summary>
public sealed class FeedRefreshWorker(
    IServiceScopeFactory scopes,
    IFeedRefreshService refresh,
    IOptions<FeedsOptions> options,
    TimeProvider time,
    ILogger<FeedRefreshWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.BackgroundRefreshInterval;
        if (interval <= TimeSpan.Zero)
        {
            return;
        }
        using var timer = new PeriodicTimer(interval, time);
        do
        {
            try
            {
                List<long> feedIds;
                using (var scope = scopes.CreateScope())
                {
                    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    feedIds = await db.Subscriptions.Select(s => s.FeedId).Distinct().ToListAsync(stoppingToken);
                }
                await refresh.RefreshStaleAsync(feedIds, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Keep the worker alive. The next tick tries again.
                logger.LogError(ex, "Background feed refresh failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}