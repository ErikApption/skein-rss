using System.Threading.Channels;
using Microsoft.Extensions.Options;
using SkeinRss.Options;
using SkeinRss.Reader;
using SkeinRss.Services.Feeds;

namespace SkeinRss.Services.Tagging;

/// <summary>Wakes the tagging worker when a refresh stored new items, so they do not wait for the next interval.</summary>
public interface ITaggingSignal
{
    void Signal();

    /// <summary>Waits until <see cref="Signal"/> is called or the timeout passes.</summary>
    Task WaitAsync(TimeSpan timeout, CancellationToken ct);
}

public sealed class TaggingSignal : ITaggingSignal
{
    // Holds at most one wake-up: many signals while the worker is busy become one more run.
    private readonly Channel<bool> _wakeUps = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
    });

    public void Signal() => _wakeUps.Writer.TryWrite(true);

    public async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timer.CancelAfter(timeout);
        try
        {
            await _wakeUps.Reader.ReadAsync(timer.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The timeout passed. Time for a regular run.
        }
    }
}

/// <summary>One run of the tagging queue. The worker calls it; tests call it directly.</summary>
public interface ITaggingRunner
{
    /// <summary>Tags up to <see cref="TaggingOptions.MaxItemsPerRun"/> waiting items, newest first. Returns how many it took.</summary>
    Task<int> RunOnceAsync(CancellationToken ct);
}

public sealed class TaggingRunner(
    IServiceScopeFactory scopes,
    IArticleTagService tagger,
    IFeedUpdateNotifier notifier,
    IOptions<TaggingOptions> options,
    ILogger<TaggingRunner> logger) : ITaggingRunner
{
    private readonly TaggingOptions _options = options.Value;

    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        // Loading the models happens here, on the worker, the first time.
        if (!await Task.Run(() => tagger.IsAvailable, ct))
        {
            return 0;
        }
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<TagStore>();
        var pending = await store.GetPendingAsync(Math.Max(1, _options.MaxItemsPerRun), _options.MaxAttempts, ct);
        var tagged = new List<long>();
        // A loop, because each item is awaited: the model runs on the thread pool and the result is saved before the next.
        foreach (var item in pending)
        {
            var result = await Task.Run(() => tagger.Tag(ToRequest(item)), ct);
            if (result.Failed)
            {
                await store.FailAsync(item.Id, ct);
            }
            else if (await store.SaveAsync(item.Id, result, ct))
            {
                tagged.Add(item.FeedId);
            }
        }
        if (tagged.Count > 0)
        {
            logger.LogDebug("Tagged {Count} items.", tagged.Count);
            // Open pages of these feeds reload and show the tags.
            notifier.Notify([.. tagged.Distinct()]);
        }
        return pending.Count;
    }

    private static TagRequest ToRequest(PendingItem item) =>
        new(new TagInput(item.Title, item.SummaryIsHtml ? ReaderService.StripHtml(item.Summary) : item.Summary), item.Coarse);
}

/// <summary>
/// Tags items in the background, so refreshing feeds never waits for the models. It runs every
/// <see cref="TaggingOptions.WorkerInterval"/> and when a refresh brings new items. After a full batch it goes on at
/// once, so a backlog drains newest first. Zero or a negative interval turns it off.
/// </summary>
public sealed class TaggingWorker(
    ITaggingRunner runner,
    ITaggingSignal signal,
    IOptions<TaggingOptions> options,
    ILogger<TaggingWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = options.Value.WorkerInterval;
        if (!options.Value.Enabled || interval <= TimeSpan.Zero)
        {
            return;
        }
        // Let the app finish starting before the first, slow, model load.
        await Task.Yield();
        // A loop, because every run and every wait is awaited.
        while (!stoppingToken.IsCancellationRequested)
        {
            var full = false;
            try
            {
                full = await runner.RunOnceAsync(stoppingToken) >= options.Value.MaxItemsPerRun;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Keep the worker alive. The next run tries again.
                logger.LogError(ex, "Background tagging failed.");
            }
            if (!full)
            {
                await signal.WaitAsync(interval, stoppingToken);
            }
        }
    }
}
