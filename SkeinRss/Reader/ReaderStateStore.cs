using Microsoft.EntityFrameworkCore;
using SkeinRss.Data;

namespace SkeinRss.Reader;

/// <summary>
/// What the server knows about a user's reading: the stories read, the two saved lists (newest first), and the
/// stories the user is not interested in.
/// </summary>
public sealed record ReaderSnapshot(
    IReadOnlySet<long> Read,
    IReadOnlyList<SavedArticle> ReadLater,
    IReadOnlyList<SavedArticle> Recent,
    IReadOnlySet<long>? NotInterested = null)
{
    public static ReaderSnapshot Empty { get; } = new(new HashSet<long>(), [], []);
}

/// <summary>
/// Keeps the reading state of users on the server, so all their devices see the same state. The state is the user's
/// <see cref="ArticleInteraction"/> rows, which are also the analytics log.
/// </summary>
public interface IReaderStateStore
{
    Task<ReaderSnapshot> LoadAsync(string userId, CancellationToken ct);

    /// <summary>
    /// The user opened a story. The lead is recorded as opened and the story's other sources as read.
    /// Opening again is recorded again.
    /// </summary>
    Task OpenAsync(string userId, long leadItemId, IReadOnlyCollection<long> otherItemIds, CancellationToken ct);

    /// <summary>
    /// Marks items read without opening them. Items that are read already are left alone. Returns the items that
    /// were marked, which are the ones <see cref="UndoMarkReadAsync"/> can give back.
    /// </summary>
    Task<IReadOnlyList<long>> MarkReadAsync(string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct);

    /// <summary>
    /// Takes back "marked read" for the items. Returns the items that are unread now: an item that was opened or
    /// marked not interested in the meantime stays read.
    /// </summary>
    Task<IReadOnlyList<long>> UndoMarkReadAsync(string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct);

    /// <summary>
    /// The user is not interested in a story. The lead is recorded as not interested and the other sources as read.
    /// Saying it again for the same lead is not recorded again.
    /// </summary>
    Task NotInterestedAsync(string userId, long leadItemId, IReadOnlyCollection<long> otherItemIds, CancellationToken ct);

    /// <summary>
    /// Takes back "not interested" for the items. Returns the items that are unread now: an item that was also
    /// opened or marked read stays read.
    /// </summary>
    Task<IReadOnlyList<long>> UndoNotInterestedAsync(string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct);

    /// <summary>Records that an item stayed on screen long enough to count as seen. Items seen already are left alone.</summary>
    Task MarkSeenAsync(string userId, long itemId, CancellationToken ct);

    /// <summary>Returns true when the item is now saved, false when it was removed or does not exist.</summary>
    Task<bool> ToggleReadLaterAsync(string userId, long itemId, CancellationToken ct);

    /// <summary>Adds state that used to live in the browser. Anything already on the server stays.</summary>
    Task ImportAsync(string userId, ReaderSnapshot snapshot, CancellationToken ct);
}

public sealed class ReaderStateStore(IServiceScopeFactory scopes, TimeProvider time) : IReaderStateStore
{
    private const int ChunkSize = 500;
    private static readonly InteractionKind[] ReadKinds = [InteractionKind.Opened, InteractionKind.MarkedRead, InteractionKind.NotInterested];

    // ---- Loading ---------------------------------------------------------------------------

    public async Task<ReaderSnapshot> LoadAsync(string userId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var rows = await db.ArticleInteractions.AsNoTracking()
            .Where(i => i.UserId == userId)
            .OrderByDescending(i => i.Id)
            .Select(i => new { i.FeedItemId, i.Kind })
            .ToListAsync(ct);

        var read = rows.Where(r => ReadKinds.Contains(r.Kind)).Select(r => r.FeedItemId).ToHashSet();
        var notInterested = rows.Where(r => r.Kind == InteractionKind.NotInterested).Select(r => r.FeedItemId).ToHashSet();
        var readLaterIds = NewestFirst(rows.Where(r => r.Kind == InteractionKind.SavedForLater).Select(r => r.FeedItemId));
        var recentIds = NewestFirst(rows.Where(r => r.Kind == InteractionKind.Opened).Select(r => r.FeedItemId)).Take(ReaderState.MaxRecent).ToList();

        var articles = await LoadArticlesAsync(db, userId, [.. readLaterIds, .. recentIds], ct);

        return new ReaderSnapshot(read, Pick(articles, readLaterIds), Pick(articles, recentIds), notInterested);
    }

    /// <summary>Each item once, in the order it first appears.</summary>
    private static List<long> NewestFirst(IEnumerable<long> itemIds) => itemIds.Distinct().ToList();

    private static List<SavedArticle> Pick(Dictionary<long, SavedArticle> articles, IEnumerable<long> ids) =>
        ids.Where(articles.ContainsKey).Select(id => articles[id]).ToList();

    /// <summary>The stories of the saved lists, cut from the items. The source is named as the user knows it.</summary>
    private static async Task<Dictionary<long, SavedArticle>> LoadArticlesAsync(
        AppDbContext db, string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct)
    {
        var customTitles = await db.Subscriptions.AsNoTracking()
            .Where(s => s.UserId == userId && s.CustomTitle != null)
            .ToDictionaryAsync(s => s.FeedId, s => s.CustomTitle!, ct);

        // A loop, because each chunk is a query that has to be awaited.
        var articles = new Dictionary<long, SavedArticle>();
        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            var items = await db.FeedItems.AsNoTracking().Include(i => i.Feed)
                .Where(i => chunk.Contains(i.Id))
                .ToListAsync(ct);
            items.ForEach(i => articles[i.Id] = ToArticle(i, customTitles.GetValueOrDefault(i.FeedId)));
        }

        return articles;
    }

    private static SavedArticle ToArticle(FeedItem item, string? customTitle) =>
        new(
            item.Id,
            item.Title,
            item.SummaryIsHtml ? ReaderService.StripHtml(item.Summary) : item.Summary,
            customTitle ?? item.Feed!.Title,
            ReaderService.IconOrFavicon(item.Feed!.IconUrl, item.Feed.SiteUrl),
            item.Link ?? "",
            item.ImageUrl,
            new DateTimeOffset(DateTime.SpecifyKind(item.PublishedUtc, DateTimeKind.Utc)),
            item.Feed.AccentColor);

    // ---- Changing --------------------------------------------------------------------------

    public async Task OpenAsync(string userId, long leadItemId, IReadOnlyCollection<long> otherItemIds, CancellationToken ct)
    {
        await AddAsync(userId, InteractionKind.Opened, [leadItemId], [], ct);
        await AddAsync(userId, InteractionKind.MarkedRead, otherItemIds, ReadKinds, ct);
    }

    public Task<IReadOnlyList<long>> MarkReadAsync(string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct) =>
        AddAsync(userId, InteractionKind.MarkedRead, itemIds, ReadKinds, ct);

    public Task<IReadOnlyList<long>> UndoMarkReadAsync(string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct) =>
        RemoveAsync(userId, InteractionKind.MarkedRead, itemIds, ct);

    public Task<IReadOnlyList<long>> UndoNotInterestedAsync(string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct) =>
        RemoveAsync(userId, InteractionKind.NotInterested, itemIds, ct);

    /// <summary>Deletes the rows of the kind for the items. Returns the items that have no read row left.</summary>
    private async Task<IReadOnlyList<long>> RemoveAsync(string userId, InteractionKind kind, IReadOnlyCollection<long> itemIds, CancellationToken ct)
    {
        var unread = new List<long>();
        // A loop, because the chunks are changed one after another: SQLite takes one writer at a time.
        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.ArticleInteractions
                .Where(i => i.UserId == userId && chunk.Contains(i.FeedItemId) && i.Kind == kind)
                .ExecuteDeleteAsync(ct);
            var stillRead = await db.ArticleInteractions
                .Where(i => i.UserId == userId && chunk.Contains(i.FeedItemId) && ReadKinds.Contains(i.Kind))
                .Select(i => i.FeedItemId)
                .ToListAsync(ct);
            unread.AddRange(chunk.Except(stillRead));
        }

        return unread;
    }

    public async Task NotInterestedAsync(string userId, long leadItemId, IReadOnlyCollection<long> otherItemIds, CancellationToken ct)
    {
        await AddAsync(userId, InteractionKind.NotInterested, [leadItemId], [InteractionKind.NotInterested], ct);
        await AddAsync(userId, InteractionKind.MarkedRead, otherItemIds, ReadKinds, ct);
    }

    public Task MarkSeenAsync(string userId, long itemId, CancellationToken ct) =>
        AddAsync(userId, InteractionKind.Seen, [itemId], [InteractionKind.Seen], ct);

    public async Task<bool> ToggleReadLaterAsync(string userId, long itemId, CancellationToken ct)
    {
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var saved = await db.ArticleInteractions
                .Where(i => i.UserId == userId && i.FeedItemId == itemId && i.Kind == InteractionKind.SavedForLater)
                .ToListAsync(ct);
            if (saved.Count > 0)
            {
                db.ArticleInteractions.RemoveRange(saved);
                await db.SaveChangesAsync(ct);
                return false;
            }
        }

        await AddAsync(userId, InteractionKind.SavedForLater, [itemId], [], ct);
        return await IsSavedAsync(userId, itemId, ct);
    }

    public async Task ImportAsync(string userId, ReaderSnapshot snapshot, CancellationToken ct)
    {
        // The lists are newest first, and a newer row has a higher id, so they are added oldest first.
        await AddAsync(userId, InteractionKind.MarkedRead, [.. snapshot.Read], ReadKinds, ct);
        await AddAsync(userId, InteractionKind.SavedForLater, Oldest(snapshot.ReadLater), [InteractionKind.SavedForLater], ct);
        await AddAsync(userId, InteractionKind.Opened, Oldest(snapshot.Recent), [InteractionKind.Opened], ct);
    }

    private static List<long> Oldest(IReadOnlyList<SavedArticle> newestFirst) =>
        newestFirst.Select(a => a.Id).Reverse().ToList();

    // ---- Helpers ---------------------------------------------------------------------------

    private async Task<bool> IsSavedAsync(string userId, long itemId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.ArticleInteractions.AnyAsync(
            i => i.UserId == userId && i.FeedItemId == itemId && i.Kind == InteractionKind.SavedForLater, ct);
    }

    /// <summary>
    /// Adds a row of the kind for each item, in the order given. Items that do not exist any more get none, and
    /// neither do items that already have a row of one of <paramref name="skipIfHas"/>. Returns the items that got a row.
    /// </summary>
    private async Task<IReadOnlyList<long>> AddAsync(
        string userId, InteractionKind kind, IReadOnlyCollection<long> itemIds, IReadOnlyCollection<InteractionKind> skipIfHas, CancellationToken ct)
    {
        var added = new List<long>();
        // A loop, because the chunks are saved one after another: SQLite takes one writer at a time.
        foreach (var chunk in itemIds.Distinct().Chunk(ChunkSize))
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            var existing = await db.FeedItems.Where(i => chunk.Contains(i.Id)).Select(i => i.Id).ToListAsync(ct);
            var skip = skipIfHas.Count == 0
                ? []
                : await db.ArticleInteractions
                    .Where(i => i.UserId == userId && chunk.Contains(i.FeedItemId) && skipIfHas.Contains(i.Kind))
                    .Select(i => i.FeedItemId)
                    .ToListAsync(ct);

            var now = time.GetUtcNow().UtcDateTime;
            var ids = chunk.Where(id => existing.Contains(id) && !skip.Contains(id)).ToList();
            db.ArticleInteractions.AddRange(ids
                .Select(id => new ArticleInteraction { UserId = userId, FeedItemId = id, Kind = kind, OccurredUtc = now }));
            await db.SaveChangesAsync(ct);
            added.AddRange(ids);
        }

        return added;
    }
}