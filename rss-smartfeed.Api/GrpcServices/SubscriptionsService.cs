using System.Security.Claims;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using RssSmartfeed.Api.Data;
using RssSmartfeed.Api.Options;
using RssSmartfeed.Api.Services.Feeds;
using Rpc = RssSmartfeed.Api.Grpc;

namespace RssSmartfeed.Api.GrpcServices;

[Authorize]
public class SubscriptionsService(
    AppDbContext db,
    IFeedFetcher fetcher,
    IFeedCategorizer categorizer,
    IOptions<FeedsOptions> options) : Rpc.Subscriptions.SubscriptionsBase
{
    internal static string UserId(ServerCallContext context) =>
        context.GetHttpContext().User.FindFirstValue(OpenIddict.Abstractions.OpenIddictConstants.Claims.Subject)
        ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "Not signed in."));

    public override async Task<Rpc.Subscription> Add(Rpc.AddSubscriptionRequest request, ServerCallContext context)
    {
        var userId = UserId(context);
        var ct = context.CancellationToken;

        if (!Uri.TryCreate(request.Url?.Trim(), UriKind.Absolute, out var uri) || !NetworkGuard.IsAllowedUri(uri))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "url must be an absolute http or https URL."));
        }

        var count = await db.Subscriptions.CountAsync(s => s.UserId == userId, ct);
        if (count >= options.Value.MaxSubscriptionsPerUser)
        {
            throw new RpcException(new Status(StatusCode.ResourceExhausted, "Subscription limit reached."));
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
                throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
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
                return ToMessage(existing);
            }
        }

        var categoryName = categorizer.Categorize(request.Topics, feed.Title, null, feed.Url);
        var category = await GetOrCreateCategoryAsync(userId, categoryName, isAuto: true, ct);

        var subscription = new Data.Subscription
        {
            UserId = userId,
            Feed = feed,
            Category = category,
            CustomTitle = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim(),
        };
        db.Subscriptions.Add(subscription);
        await db.SaveChangesAsync(ct);
        return ToMessage(subscription);
    }

    public override async Task<Rpc.ListSubscriptionsResponse> List(Empty request, ServerCallContext context)
    {
        var userId = UserId(context);
        var subs = await db.Subscriptions
            .Include(s => s.Feed).Include(s => s.Category)
            .Where(s => s.UserId == userId)
            .OrderBy(s => s.Category!.Name).ThenBy(s => s.Feed!.Title)
            .ToListAsync(context.CancellationToken);

        var response = new Rpc.ListSubscriptionsResponse();
        response.Subscriptions.AddRange(subs.Select(ToMessage));
        return response;
    }

    public override async Task<Empty> Remove(Rpc.RemoveSubscriptionRequest request, ServerCallContext context)
    {
        var userId = UserId(context);
        var ct = context.CancellationToken;
        var sub = await db.Subscriptions.FirstOrDefaultAsync(s => s.Id == request.SubscriptionId && s.UserId == userId, ct)
            ?? throw new RpcException(new Status(StatusCode.NotFound, "Subscription not found."));

        db.Subscriptions.Remove(sub);
        await db.SaveChangesAsync(ct);

        // Drop the shared feed (and its cached items) when nobody follows it any more.
        if (!await db.Subscriptions.AnyAsync(s => s.FeedId == sub.FeedId, ct))
        {
            await db.Feeds.Where(f => f.Id == sub.FeedId).ExecuteDeleteAsync(ct);
        }

        await RemoveEmptyAutoCategoriesAsync(userId, ct);
        return new Empty();
    }

    public override async Task<Rpc.Subscription> SetCategory(Rpc.SetCategoryRequest request, ServerCallContext context)
    {
        var userId = UserId(context);
        var ct = context.CancellationToken;
        var name = request.CategoryName?.Trim() ?? "";
        if (name.Length is 0 or > 60)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "category_name is required (max 60 characters)."));
        }

        var sub = await db.Subscriptions
            .Include(s => s.Feed)
            .FirstOrDefaultAsync(s => s.Id == request.SubscriptionId && s.UserId == userId, ct)
            ?? throw new RpcException(new Status(StatusCode.NotFound, "Subscription not found."));

        sub.Category = await GetOrCreateCategoryAsync(userId, name, isAuto: false, ct);
        await db.SaveChangesAsync(ct);
        await RemoveEmptyAutoCategoriesAsync(userId, ct);
        return ToMessage(sub);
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

    private static Rpc.Subscription ToMessage(Data.Subscription s) => new()
    {
        SubscriptionId = s.Id,
        FeedUrl = s.Feed!.Url,
        Title = s.CustomTitle ?? s.Feed.Title,
        SiteUrl = s.Feed.SiteUrl ?? "",
        IconUrl = s.Feed.IconUrl ?? "",
        CategoryId = s.CategoryId != 0 ? s.CategoryId : s.Category?.Id ?? 0,
        CategoryName = s.Category?.Name ?? "",
        CategoryIsAuto = s.Category?.IsAuto ?? false,
    };
}
