using Microsoft.EntityFrameworkCore;
using SkeinRss.Data;

namespace SkeinRss.Services.Tagging;

/// <summary>The tags shown on an article: topics best first, places most mentioned first.</summary>
public sealed record ArticleTags(IReadOnlyList<string> Topics, IReadOnlyList<string> Places)
{
    public static ArticleTags None { get; } = new([], []);

    public bool IsEmpty => Topics.Count == 0 && Places.Count == 0;
}

/// <summary>An item waiting to be tagged.</summary>
public sealed record PendingItem(long Id, long FeedId, string Title, string Summary, bool SummaryIsHtml, string? Coarse);

/// <summary>Reads and writes the tags of items, and the queue of items waiting for them.</summary>
public sealed class TagStore(AppDbContext db, TimeProvider time)
{
    /// <summary>Untagged items that have not failed too often, newest first.</summary>
    public Task<List<PendingItem>> GetPendingAsync(int limit, int maxAttempts, CancellationToken ct) =>
        db.FeedItems.AsNoTracking()
            .Where(i => i.TaggedUtc == null && i.TagAttempts < maxAttempts)
            .OrderByDescending(i => i.PublishedUtc)
            .ThenByDescending(i => i.Id)
            .Take(limit)
            .Select(i => new PendingItem(i.Id, i.FeedId, i.Title, i.Summary, i.SummaryIsHtml, i.Tag))
            .ToListAsync(ct);

    /// <summary>Replaces the item's tags with the result and marks it tagged. False when the item is gone.</summary>
    public async Task<bool> SaveAsync(long itemId, ArticleTagResult result, CancellationToken ct)
    {
        var item = await db.FeedItems.Include(i => i.Tags).FirstOrDefaultAsync(i => i.Id == itemId, ct);
        if (item is null)
        {
            return false;
        }
        db.ItemTags.RemoveRange(item.Tags);
        item.Tags = [.. ToRows(result)];
        item.Tag ??= result.Coarse;
        item.TaggedUtc = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Counts a failed run. The item stays in the queue until it reaches the attempts cap.</summary>
    public Task FailAsync(long itemId, CancellationToken ct) =>
        db.FeedItems.Where(i => i.Id == itemId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.TagAttempts, i => i.TagAttempts + 1), ct);

    /// <summary>Topics first, then places, each in display order. Ids keep that order.</summary>
    private static IEnumerable<ItemTag> ToRows(ArticleTagResult result) =>
        result.Topics.Select(t => new ItemTag { Kind = ItemTagKind.Topic, Name = Fit(t.Name), Score = t.Score })
            .Concat(result.Places.Select(p => new ItemTag { Kind = ItemTagKind.Place, Name = Fit(p) }));

    private static string Fit(string name) => name.Length > 100 ? name[..100] : name;

    /// <summary>The tags of the items, in one query. Items without tags are left out.</summary>
    public static async Task<Dictionary<long, ArticleTags>> LoadAsync(AppDbContext db, IReadOnlyCollection<long> itemIds, CancellationToken ct)
    {
        if (itemIds.Count == 0)
        {
            return [];
        }
        var rows = await db.ItemTags.AsNoTracking()
            .Where(t => itemIds.Contains(t.FeedItemId))
            .OrderBy(t => t.Id)
            .Select(t => new { t.FeedItemId, t.Kind, t.Name })
            .ToListAsync(ct);
        return rows
            .GroupBy(t => t.FeedItemId)
            .ToDictionary(
                g => g.Key,
                g => new ArticleTags(
                    [.. g.Where(t => t.Kind == ItemTagKind.Topic).Select(t => t.Name)],
                    [.. g.Where(t => t.Kind == ItemTagKind.Place).Select(t => t.Name)]));
    }
}
