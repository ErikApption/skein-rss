using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkeinRss.Data;
using SkeinRss.Options;
using SkeinRss.Services.Stories;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Services.Feeds;

public record UpdatesFeed(long SubscriptionId, string Title, string FeedUrl, string SiteUrl, string IconUrl, long CategoryId, string CategoryName, string? AccentColor = null, long FeedId = 0);

public record UpdatesItem(
    long ItemId,
    long SubscriptionId,
    string Title,
    string Link,
    string Summary,
    bool SummaryIsHtml,
    string Author,
    string ImageUrl,
    DateTime PublishedUtc,
    ArticleTags? Tags = null);

public record UpdatesStory(long StoryId, UpdatesItem Lead, IReadOnlyList<UpdatesItem> Alternates, DateTime PublishedUtc);

public record UpdatesCategory(long CategoryId, string Name, IReadOnlyList<UpdatesStory> Stories);

public record UpdatesError(long SubscriptionId, string FeedUrl, string Message);

public record Updates(
    DateTime GeneratedUtc,
    IReadOnlyList<UpdatesFeed> Feeds,
    IReadOnlyList<UpdatesCategory> Categories,
    IReadOnlyList<UpdatesError> Errors);

/// <summary>Cached feed content for every subscription of one user. Used by the web UI.</summary>
public interface IUpdatesService
{
    Task<Updates> GetAsync(string userId, int days, CancellationToken ct);
}

public sealed class UpdatesService(
    AppDbContext db,
    IFeedRefreshService refresh,
    IStoryClusterer clusterer,
    IOptions<FeedsOptions> feedsOptions,
    IOptions<StoriesOptions> storiesOptions,
    TimeProvider time) : IUpdatesService
{
    public const int DefaultDays = 1;
    public const int MaxDays = 30;

    public async Task<Updates> GetAsync(string userId, int days, CancellationToken ct)
    {
        days = days <= 0 ? DefaultDays : Math.Min(days, MaxDays);
        var now = time.GetUtcNow().UtcDateTime;

        var subs = await db.Subscriptions.AsNoTracking()
            .Include(s => s.Feed).Include(s => s.Category)
            .Where(s => s.UserId == userId)
            .ToListAsync(ct);

        if (subs.Count == 0)
        {
            return new Updates(now, [], [], []);
        }

        // Refresh happens only for feeds older than the TTL. Everything else is served from the cache.
        var feedIds = subs.Select(s => s.FeedId).ToList();
        await refresh.RefreshStaleAsync(feedIds, ct);
        // The refresh runs in its own scope and can change the feed rows (title, icon, accent color). Read them again.
        subs = await db.Subscriptions.AsNoTracking()
            .Include(s => s.Feed).Include(s => s.Category)
            .Where(s => s.UserId == userId)
            .ToListAsync(ct);

        var errorsByFeed = await db.Feeds.AsNoTracking()
            .Where(f => feedIds.Contains(f.Id) && f.LastError != null)
            .Select(f => new { f.Id, f.LastError })
            .ToDictionaryAsync(f => f.Id, f => f.LastError!, ct);

        var cutoff = now.AddDays(-days);
        var rows = await db.FeedItems.AsNoTracking()
            .Where(i => feedIds.Contains(i.FeedId) && i.PublishedUtc >= cutoff)
            .OrderByDescending(i => i.PublishedUtc)
            .Take(feedsOptions.Value.MaxItemsPerResponse)
            .ToListAsync(ct);

        var tags = await TagStore.LoadAsync(db, [.. rows.Select(r => r.Id)], ct);
        var subByFeed = subs.ToDictionary(s => s.FeedId);
        var byCategoryMode = storiesOptions.Value.CategoryMode == StoryCategoryMode.WithinCategory;
        var itemsById = rows.ToDictionary(r => r.Id);

        var groups = clusterer.Cluster(rows.Select(r => new ClusterItem(
            r.Id,
            r.FeedId,
            byCategoryMode ? subByFeed[r.FeedId].CategoryId : 0,
            r.Title,
            r.Summary,
            r.SummaryIsHtml,
            r.PublishedUtc,
            r.ImageUrl is not null)).ToList());

        var feeds = new List<UpdatesFeed>();
        var errors = new List<UpdatesError>();
        foreach (var s in subs.OrderBy(s => s.Category!.Name).ThenBy(s => s.Feed!.Title))
        {
            feeds.Add(new UpdatesFeed(
                s.Id,
                s.CustomTitle ?? s.Feed!.Title,
                s.Feed!.Url,
                s.Feed.SiteUrl ?? "",
                s.Feed.IconUrl ?? "",
                s.CategoryId,
                s.Category!.Name,
                s.Feed.AccentColor,
                s.FeedId));

            if (errorsByFeed.TryGetValue(s.FeedId, out var message))
            {
                errors.Add(new UpdatesError(s.Id, s.Feed.Url, message));
            }
        }

        UpdatesItem ToItem(FeedItem item) => new(
            item.Id,
            subByFeed[item.FeedId].Id,
            item.Title,
            item.Link ?? "",
            item.Summary,
            item.SummaryIsHtml,
            item.Author ?? "",
            item.ImageUrl ?? "",
            DateTime.SpecifyKind(item.PublishedUtc, DateTimeKind.Utc),
            tags.GetValueOrDefault(item.Id));

        var maxAlternates = storiesOptions.Value.MaxAlternates;
        var byCategory = groups.GroupBy(g => subByFeed[itemsById[g.LeadId].FeedId].CategoryId);
        var categoryNames = subs.GroupBy(s => s.CategoryId).ToDictionary(g => g.Key, g => g.First().Category!.Name);

        var categories = new List<UpdatesCategory>();
        foreach (var category in byCategory.OrderBy(c => categoryNames[c.Key]))
        {
            var stories = category
                .OrderByDescending(g => g.PublishedUtc)
                .Select(group => new UpdatesStory(
                    group.LeadId,
                    ToItem(itemsById[group.LeadId]),
                    group.AlternateIds.Take(maxAlternates).Select(id => ToItem(itemsById[id])).ToList(),
                    DateTime.SpecifyKind(group.PublishedUtc, DateTimeKind.Utc)))
                .ToList();
            categories.Add(new UpdatesCategory(category.Key, categoryNames[category.Key], stories));
        }

        return new Updates(now, feeds, categories, errors);
    }

    /// <summary>
    /// Drops items that repeat another item's exact title and summary, whatever feed they come from.
    /// Of a set of copies it keeps one with an image, then the one stored first.
    /// </summary>
    internal static List<FeedItem> RemoveDuplicates(List<FeedItem> rows)
    {
        var keep = new Dictionary<(string, string), FeedItem>();
        foreach (var row in rows)
        {
            var key = (row.Title, row.Summary);
            if (!keep.TryGetValue(key, out var current)
                || (row.ImageUrl is not null && current.ImageUrl is null)
                || ((row.ImageUrl is null) == (current.ImageUrl is null) && row.Id < current.Id))
            {
                keep[key] = row;
            }
        }
        return rows.Where(r => keep[(r.Title, r.Summary)].Id == r.Id).ToList();
    }
}
