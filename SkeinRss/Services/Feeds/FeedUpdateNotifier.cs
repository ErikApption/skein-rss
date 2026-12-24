namespace SkeinRss.Services.Feeds;

/// <summary>
/// Tells open reader circuits that feeds got new items. A singleton: the refresh raises it, each Blazor
/// circuit listens for the feeds its user follows. Handlers run on the refreshing thread and must not block.
/// </summary>
public interface IFeedUpdateNotifier
{
    event Action<IReadOnlyCollection<long>>? FeedsUpdated;
    void Notify(IReadOnlyCollection<long> feedIds);
}

public sealed class FeedUpdateNotifier(ILogger<FeedUpdateNotifier> logger) : IFeedUpdateNotifier
{
    public event Action<IReadOnlyCollection<long>>? FeedsUpdated;

    public void Notify(IReadOnlyCollection<long> feedIds)
    {
        if (feedIds.Count == 0 || FeedsUpdated is not { } handlers)
        {
            return;
        }
        // One failing listener must not stop the others, nor the refresh.
        foreach (var handler in handlers.GetInvocationList().Cast<Action<IReadOnlyCollection<long>>>())
        {
            try
            {
                handler(feedIds);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "A feed update listener failed.");
            }
        }
    }
}