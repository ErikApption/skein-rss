using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkeinRss.Data;
using SkeinRss.Options;
using SkeinRss.Services.Feeds;
using SkeinRss.Services.Stories;

namespace SkeinRss.Services.Diagnostics;

/// <summary>Everything needed to rerun the story grouping offline, and what it produced.</summary>
public sealed record ItemsExport(
    int FormatVersion,
    DateTime GeneratedUtc,
    int WindowDays,
    DateTime CutoffUtc,
    StoriesOptions StoryOptions,
    int MaxItemsPerResponse,
    IReadOnlyList<ExportFeed> Feeds,
    IReadOnlyList<ExportItem> Items,
    IReadOnlyList<ExportStory> Stories);

/// <param name="FeedId">The shared feed. Items from one feed never group together.</param>
/// <param name="SubscriptionId">The user's subscription to it, as used in the app's URLs.</param>
public sealed record ExportFeed(
    long FeedId,
    long SubscriptionId,
    string Title,
    string Url,
    string? SiteUrl,
    string? IconUrl,
    string? AccentColor,
    long CategoryId,
    string CategoryName,
    bool CategoryIsAuto,
    DateTime? LastFetchedUtc,
    string? LastError);

/// <param name="GroupKey">The key the grouping compares: the category id in <c>WithinCategory</c> mode, otherwise 0.</param>
/// <param name="DuplicateOfId">Set when the item repeats another item's exact title and summary. Duplicates are dropped before grouping.</param>
/// <param name="StoryId">The lead item id of the story the item ended up in. Null for dropped duplicates.</param>
public sealed record ExportItem(
    long Id,
    long FeedId,
    long SubscriptionId,
    long CategoryId,
    long GroupKey,
    string Guid,
    string Title,
    string Summary,
    bool SummaryIsHtml,
    string? Link,
    string? Author,
    string? ImageUrl,
    bool HasImage,
    DateTime PublishedUtc,
    long? DuplicateOfId,
    long? StoryId);

public sealed record ExportStory(long LeadId, IReadOnlyList<long> AlternateIds, DateTime PublishedUtc, long CategoryId);

public interface IItemsExporter
{
    Task<ItemsExport> ExportAsync(string userId, int days, CancellationToken ct);
}

/// <summary>Reads the cache only. It never fetches feeds, so a download does not change what it describes.</summary>
public sealed class ItemsExporter(
    AppDbContext db,
    IStoryClusterer clusterer,
    IOptions<FeedsOptions> feedsOptions,
    IOptions<StoriesOptions> storiesOptions,
    TimeProvider time) : IItemsExporter
{
    public const int FormatVersion = 1;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public async Task<ItemsExport> ExportAsync(string userId, int days, CancellationToken ct)
    {
        days = Math.Clamp(days, 1, UpdatesService.MaxDays);
        var now = time.GetUtcNow().UtcDateTime;
        var cutoff = now.AddDays(-days);
        var stories = storiesOptions.Value;
        var subs = await db.Subscriptions.AsNoTracking()
            .Include(s => s.Feed).Include(s => s.Category)
            .Where(s => s.UserId == userId)
            .ToListAsync(ct);
        var subByFeed = subs.ToDictionary(s => s.FeedId);
        var feedIds = subByFeed.Keys.ToList();

        // The same query as the reader, so the export holds exactly the items the grouping saw.
        var rows = await db.FeedItems.AsNoTracking()
            .Where(i => feedIds.Contains(i.FeedId) && i.PublishedUtc >= cutoff)
            .OrderByDescending(i => i.PublishedUtc)
            .Take(feedsOptions.Value.MaxItemsPerResponse)
            .ToListAsync(ct);
        var kept = UpdatesService.RemoveDuplicates(rows);
        var keptIds = kept.Select(r => r.Id).ToHashSet();
        var keeperByKey = kept.ToDictionary(r => (r.Title, r.Summary), r => r.Id);

        var byCategory = stories.CategoryMode == StoryCategoryMode.WithinCategory;
        long GroupKey(FeedItem r) => byCategory ? subByFeed[r.FeedId].CategoryId : 0;
        var groups = clusterer.Cluster(kept.Select(r => new ClusterItem(
            r.Id, r.FeedId, GroupKey(r), r.Title, r.Summary, r.SummaryIsHtml, r.PublishedUtc, r.ImageUrl is not null)).ToList());
        var storyOf = new Dictionary<long, long>();
        foreach (var g in groups)
        {
            storyOf[g.LeadId] = g.LeadId;
            foreach (var id in g.AlternateIds)
            {
                storyOf[id] = g.LeadId;
            }
        }

        static DateTime Utc(DateTime d) => DateTime.SpecifyKind(d, DateTimeKind.Utc);
        var items = rows.Select(r => new ExportItem(
            r.Id,
            r.FeedId,
            subByFeed[r.FeedId].Id,
            subByFeed[r.FeedId].CategoryId,
            GroupKey(r),
            r.Guid,
            r.Title,
            r.Summary,
            r.SummaryIsHtml,
            r.Link,
            r.Author,
            r.ImageUrl,
            r.ImageUrl is not null,
            Utc(r.PublishedUtc),
            keptIds.Contains(r.Id) ? null : keeperByKey[(r.Title, r.Summary)],
            storyOf.TryGetValue(r.Id, out var story) ? story : null)).ToList();
        var feeds = subs
            .OrderBy(s => s.Category!.Name).ThenBy(s => s.Feed!.Title)
            .Select(s => new ExportFeed(
                s.FeedId,
                s.Id,
                s.CustomTitle ?? s.Feed!.Title,
                s.Feed!.Url,
                s.Feed.SiteUrl,
                FeedIcons.Resolve(s.Feed.IconUrl, s.Feed.SiteUrl),
                s.Feed.AccentColor,
                s.CategoryId,
                s.Category!.Name,
                s.Category.IsAuto,
                s.Feed.LastFetchedUtc is { } f ? Utc(f) : null,
                s.Feed.LastError))
            .ToList();
        var itemsById = rows.ToDictionary(r => r.Id);
        var exportStories = groups.Select(g => new ExportStory(
            g.LeadId, g.AlternateIds, Utc(g.PublishedUtc), subByFeed[itemsById[g.LeadId].FeedId].CategoryId)).ToList();

        return new ItemsExport(
            FormatVersion, now, days, cutoff, stories, feedsOptions.Value.MaxItemsPerResponse, feeds, items, exportStories);
    }
}