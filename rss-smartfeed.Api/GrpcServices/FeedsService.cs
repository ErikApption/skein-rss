using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RssSmartfeed.Api.Data;
using RssSmartfeed.Api.Options;
using RssSmartfeed.Api.Services.Feeds;
using RssSmartfeed.Api.Services.Stories;
using Rpc = RssSmartfeed.Api.Grpc;

namespace RssSmartfeed.Api.GrpcServices;

[Authorize]
public class FeedsService(
    AppDbContext db,
    IFeedRefreshService refresh,
    IStoryClusterer clusterer,
    IOptions<FeedsOptions> feedsOptions,
    IOptions<StoriesOptions> storiesOptions,
    TimeProvider time) : Rpc.Feeds.FeedsBase
{
    private const int DefaultDays = 1;
    private const int MaxDays = 30;

    public override async Task<Rpc.GetUpdatesResponse> GetUpdates(Rpc.GetUpdatesRequest request, ServerCallContext context)
    {
        var userId = SubscriptionsService.UserId(context);
        var ct = context.CancellationToken;
        var days = request.Days <= 0 ? DefaultDays : Math.Min(request.Days, MaxDays);
        var now = time.GetUtcNow().UtcDateTime;

        var subs = await db.Subscriptions.AsNoTracking()
            .Include(s => s.Feed).Include(s => s.Category)
            .Where(s => s.UserId == userId)
            .ToListAsync(ct);

        var response = new Rpc.GetUpdatesResponse { GeneratedAt = Timestamp.FromDateTime(now) };
        if (subs.Count == 0)
        {
            return response;
        }

        // Refresh happens only for feeds older than the TTL. Everything else is served from the cache.
        var feedIds = subs.Select(s => s.FeedId).ToList();
        await refresh.RefreshStaleAsync(feedIds, ct);

        var errors = await db.Feeds.AsNoTracking()
            .Where(f => feedIds.Contains(f.Id) && f.LastError != null)
            .Select(f => new { f.Id, f.LastError })
            .ToDictionaryAsync(f => f.Id, f => f.LastError!, ct);

        var cutoff = now.AddDays(-days);
        var rows = await db.FeedItems.AsNoTracking()
            .Where(i => feedIds.Contains(i.FeedId) && i.PublishedUtc >= cutoff)
            .OrderByDescending(i => i.PublishedUtc)
            .Take(feedsOptions.Value.MaxItemsPerResponse)
            .ToListAsync(ct);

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

        foreach (var s in subs.OrderBy(s => s.Category!.Name).ThenBy(s => s.Feed!.Title))
        {
            response.Feeds.Add(new Rpc.FeedInfo
            {
                SubscriptionId = s.Id,
                Title = s.CustomTitle ?? s.Feed!.Title,
                FeedUrl = s.Feed!.Url,
                SiteUrl = s.Feed.SiteUrl ?? "",
                IconUrl = s.Feed.IconUrl ?? "",
                CategoryId = s.CategoryId,
            });

            if (errors.TryGetValue(s.FeedId, out var message))
            {
                response.Errors.Add(new Rpc.FeedError { SubscriptionId = s.Id, FeedUrl = s.Feed.Url, Message = message });
            }
        }

        var maxAlternates = storiesOptions.Value.MaxAlternates;
        var byCategory = groups.GroupBy(g => subByFeed[itemsById[g.LeadId].FeedId].CategoryId);
        var categoryNames = subs.GroupBy(s => s.CategoryId).ToDictionary(g => g.Key, g => g.First().Category!.Name);
        foreach (var category in byCategory.OrderBy(c => categoryNames[c.Key]))
        {
            var message = new Rpc.CategoryStories { CategoryId = category.Key, Name = categoryNames[category.Key] };
            foreach (var group in category.OrderByDescending(g => g.PublishedUtc))
            {
                var story = new Rpc.Story
                {
                    StoryId = group.LeadId,
                    Lead = ToMessage(itemsById[group.LeadId], subByFeed),
                    PublishedAt = ToTimestamp(group.PublishedUtc),
                };
                story.Alternates.AddRange(group.AlternateIds.Take(maxAlternates).Select(id => ToMessage(itemsById[id], subByFeed)));
                message.Stories.Add(story);
            }

            response.Categories.Add(message);
        }

        return response;
    }

    private static Rpc.FeedItem ToMessage(FeedItem item, Dictionary<long, Data.Subscription> subByFeed) => new()
    {
        ItemId = item.Id,
        SubscriptionId = subByFeed[item.FeedId].Id,
        Title = item.Title,
        Link = item.Link ?? "",
        Summary = item.Summary,
        SummaryIsHtml = item.SummaryIsHtml,
        Author = item.Author ?? "",
        ImageUrl = item.ImageUrl ?? "",
        PublishedAt = ToTimestamp(item.PublishedUtc),
    };

    private static Timestamp ToTimestamp(DateTime utc) =>
        Timestamp.FromDateTime(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
}
