using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkeinRss.Services.Feeds;
using Rpc = SkeinRss.Grpc;

namespace SkeinRss.GrpcServices;

[Authorize]
public class FeedsService(IUpdatesService updates) : Rpc.Feeds.FeedsBase
{
    public override async Task<Rpc.GetUpdatesResponse> GetUpdates(Rpc.GetUpdatesRequest request, ServerCallContext context)
    {
        var userId = SubscriptionsService.UserId(context);
        var result = await updates.GetAsync(userId, request.Days, context.CancellationToken);

        var response = new Rpc.GetUpdatesResponse { GeneratedAt = ToTimestamp(result.GeneratedUtc) };

        response.Feeds.AddRange(result.Feeds.Select(f => new Rpc.FeedInfo
        {
            SubscriptionId = f.SubscriptionId,
            Title = f.Title,
            FeedUrl = f.FeedUrl,
            SiteUrl = f.SiteUrl,
            IconUrl = f.IconUrl,
            CategoryId = f.CategoryId,
        }));

        response.Errors.AddRange(result.Errors.Select(e => new Rpc.FeedError
        {
            SubscriptionId = e.SubscriptionId,
            FeedUrl = e.FeedUrl,
            Message = e.Message,
        }));

        foreach (var category in result.Categories)
        {
            var message = new Rpc.CategoryStories { CategoryId = category.CategoryId, Name = category.Name };
            foreach (var story in category.Stories)
            {
                var item = new Rpc.Story
                {
                    StoryId = story.StoryId,
                    Lead = ToMessage(story.Lead),
                    PublishedAt = ToTimestamp(story.PublishedUtc),
                };
                item.Alternates.AddRange(story.Alternates.Select(ToMessage));
                message.Stories.Add(item);
            }

            response.Categories.Add(message);
        }

        return response;
    }

    private static Rpc.FeedItem ToMessage(UpdatesItem item) => new()
    {
        ItemId = item.ItemId,
        SubscriptionId = item.SubscriptionId,
        Title = item.Title,
        Link = item.Link,
        Summary = item.Summary,
        SummaryIsHtml = item.SummaryIsHtml,
        Author = item.Author,
        ImageUrl = item.ImageUrl,
        PublishedAt = ToTimestamp(item.PublishedUtc),
    };

    private static Timestamp ToTimestamp(DateTime utc) =>
        Timestamp.FromDateTime(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
}
