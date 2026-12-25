using Microsoft.EntityFrameworkCore;
using SkeinRss.Data;

namespace SkeinRss.Services.Analytics;

/// <summary>Stores which stories a user opened and which they only marked read, for later recommendations.</summary>
public interface IInteractionRecorder
{
    Task RecordAsync(string userId, InteractionKind kind, IReadOnlyCollection<long> feedItemIds, CancellationToken ct);
}

public sealed class InteractionRecorder(AppDbContext db, TimeProvider time, ILogger<InteractionRecorder> log) : IInteractionRecorder
{
    public async Task RecordAsync(string userId, InteractionKind kind, IReadOnlyCollection<long> feedItemIds, CancellationToken ct)
    {
        if (feedItemIds.Count == 0)
        {
            return;
        }

        try
        {
            // Saved and recently read stories can outlive their feed item. Those have nothing to refer to.
            var ids = feedItemIds.Distinct().ToList();
            var existing = await db.FeedItems.Where(i => ids.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct);

            var now = time.GetUtcNow().UtcDateTime;
            db.ArticleInteractions.AddRange(existing.Select(id => new ArticleInteraction
            {
                UserId = userId,
                FeedItemId = id,
                Kind = kind,
                OccurredUtc = now,
            }));
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Analytics must never break reading.
            log.LogWarning(ex, "Could not record {Count} {Kind} interaction(s).", feedItemIds.Count, kind);
        }
    }
}