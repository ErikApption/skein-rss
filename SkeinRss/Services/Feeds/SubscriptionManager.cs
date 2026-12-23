using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkeinRss.Data;
using SkeinRss.Options;

namespace SkeinRss.Services.Feeds;

public enum SubscriptionFailure
{
    InvalidArgument,
    NotFound,
    LimitReached,
}

/// <summary>A request the user can fix or that cannot be satisfied. The message is safe to show.</summary>
public class SubscriptionException(SubscriptionFailure failure, string message) : Exception(message)
{
    public SubscriptionFailure Failure { get; } = failure;
}

public record SubscriptionInfo(
    long SubscriptionId,
    string FeedUrl,
    string Title,
    string SiteUrl,
    string IconUrl,
    long CategoryId,
    string CategoryName,
    bool CategoryIsAuto);

/// <summary>Follows, lists, removes and categorizes a user's feeds. Shared by the gRPC API and the web UI.</summary>
public interface ISubscriptionManager
{
    Task<SubscriptionInfo> AddAsync(string userId, string url, IEnumerable<string> topics, string? title, CancellationToken ct);
    Task<IReadOnlyList<SubscriptionInfo>> ListAsync(string userId, CancellationToken ct);
    Task RemoveAsync(string userId, long subscriptionId, CancellationToken ct);
    Task<SubscriptionInfo> SetCategoryAsync(string userId, long subscriptionId, string categoryName, CancellationToken ct);
}

public sealed class SubscriptionManager(
    AppDbContext db,
    IFeedFetcher fetcher,
    IFeedCategorizer categorizer,
    IOptions<FeedsOptions> options) : ISubscriptionManager
{
    public async Task<SubscriptionInfo> AddAsync(string userId, string url, IEnumerable<string> topics, string? title, CancellationToken ct)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || !NetworkGuard.IsAllowedUri(uri))
        {
            throw new SubscriptionException(SubscriptionFailure.InvalidArgument, "url must be an absolute http or https URL.");
        }

        var count = await db.Subscriptions.CountAsync(s => s.UserId == userId, ct);
        if (count >= options.Value.MaxSubscriptionsPerUser)
        {
            throw new SubscriptionException(SubscriptionFailure.LimitReached, "Subscription limit reached.");
        }

        // Known feed: no outbound request needed.
        var feed = await db.Feeds.FirstOrDefaultAsync(f => f.Url == uri.AbsoluteUri, ct);
        if (feed is null)
        {
            DiscoveryResult found;
            try
            {
                found = await fetcher.DiscoverAsync(uri.AbsoluteUri, ct);
            }
            catch (FeedFetchException ex)
            {
                throw new SubscriptionException(SubscriptionFailure.NotFound, ex.Message);
            }

            feed = await db.Feeds.FirstOrDefaultAsync(f => f.Url == found.FeedUrl, ct);
            feed ??= db.Feeds.Add(new Feed
            {
                Url = found.FeedUrl,
                Title = found.Feed.Title,
                SiteUrl = found.Feed.SiteUrl,
                IconUrl = found.Feed.IconUrl,
            }).Entity;
        }

        if (feed.Id != 0)
        {
            var existing = await db.Subscriptions
                .Include(s => s.Feed).Include(s => s.Category)
                .FirstOrDefaultAsync(s => s.UserId == userId && s.FeedId == feed.Id, ct);
            if (existing is not null)
            {
                return ToInfo(existing);
            }
        }

        var categoryName = categorizer.Categorize(topics, feed.Title, null, feed.Url);
        var category = await GetOrCreateCategoryAsync(userId, categoryName, isAuto: true, ct);

        var subscription = new Subscription
        {
            UserId = userId,
            Feed = feed,
            Category = category,
            CustomTitle = string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
        };
        db.Subscriptions.Add(subscription);
        await db.SaveChangesAsync(ct);
        return ToInfo(subscription);
    }

    public async Task<IReadOnlyList<SubscriptionInfo>> ListAsync(string userId, CancellationToken ct)
    {
        var subs = await db.Subscriptions
            .Include(s => s.Feed).Include(s => s.Category)
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.Category!.Name).ThenBy(s => s.Feed!.Title)
            .ToListAsync(ct);
        return subs.Select(ToInfo).ToList();
    }

    public async Task RemoveAsync(string userId, long subscriptionId, CancellationToken ct)
    {
        var sub = await db.Subscriptions.FirstOrDefaultAsync(s => s.Id == subscriptionId && s.UserId == userId, ct)
            ?? throw new SubscriptionException(SubscriptionFailure.NotFound, "Subscription not found.");

        db.Subscriptions.Remove(sub);
        await db.SaveChangesAsync(ct);

        // Drop the shared feed (and its cached items) when nobody follows it any more.
        if (!await db.Subscriptions.AnyAsync(s => s.FeedId == sub.FeedId, ct))
        {
            await db.Feeds.Where(f => f.Id == sub.FeedId).ExecuteDeleteAsync(ct);
        }

        await RemoveEmptyAutoCategoriesAsync(userId, ct);
    }

    public async Task<SubscriptionInfo> SetCategoryAsync(string userId, long subscriptionId, string categoryName, CancellationToken ct)
    {
        var name = categoryName?.Trim() ?? "";
        if (name.Length is 0 or > 60)
        {
            throw new SubscriptionException(SubscriptionFailure.InvalidArgument, "category_name is required (max 60 characters).");
        }

        var sub = await db.Subscriptions
            .Include(s => s.Feed)
            .FirstOrDefaultAsync(s => s.Id == subscriptionId && s.UserId == userId, ct)
            ?? throw new SubscriptionException(SubscriptionFailure.NotFound, "Subscription not found.");

        sub.Category = await GetOrCreateCategoryAsync(userId, name, isAuto: false, ct);
        await db.SaveChangesAsync(ct);
        await RemoveEmptyAutoCategoriesAsync(userId, ct);
        return ToInfo(sub);
    }

    private async Task<Category> GetOrCreateCategoryAsync(string userId, string name, bool isAuto, CancellationToken ct)
    {
        var category = await db.Categories.FirstOrDefaultAsync(c => c.UserId == userId && c.Name == name, ct);
        return category ?? db.Categories.Add(new Category { UserId = userId, Name = name, IsAuto = isAuto }).Entity;
    }

    private Task RemoveEmptyAutoCategoriesAsync(string userId, CancellationToken ct) =>
        db.Categories
            .Where(c => c.UserId == userId && c.IsAuto && !db.Subscriptions.Any(s => s.CategoryId == c.Id))
            .ExecuteDeleteAsync(ct);

    private static SubscriptionInfo ToInfo(Subscription s) => new(
        s.Id,
        s.Feed!.Url,
        s.CustomTitle ?? s.Feed.Title,
        s.Feed.SiteUrl ?? "",
        s.Feed.IconUrl ?? "",
        s.CategoryId != 0 ? s.CategoryId : s.Category?.Id ?? 0,
        s.Category?.Name ?? "",
        s.Category?.IsAuto ?? false);
}
