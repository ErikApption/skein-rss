using Grpc.Core;
using Grpc.Net.Client;
using Grpc.Net.Client.Web;
using Google.Protobuf.WellKnownTypes;
using SkeinRss.Services.Server;
using Uno.Extensions.Authentication;
using Rpc = SkeinRss.Api.Grpc;

namespace SkeinRss.Services.Api;

/// <summary>
/// Talks to the API over gRPC-Web, which works the same on Windows, desktop and WebAssembly.
/// Messages are protobuf and gzip compressed.
/// </summary>
public sealed class RssApi : IRssApi, IDisposable
{
    private const int MaxMessageBytes = 16 * 1024 * 1024;

    private readonly IAuthenticationService _auth;
    private readonly GrpcChannel _channel;
    private readonly Rpc.FeedSearch.FeedSearchClient _search;
    private readonly Rpc.Subscriptions.SubscriptionsClient _subscriptions;
    private readonly Rpc.Feeds.FeedsClient _feeds;

    public RssApi(ITokenCache tokens, IAuthenticationService auth)
    {
        _auth = auth;
        var handler = new GrpcWebHandler(GrpcWebMode.GrpcWeb, new AccessTokenHandler(tokens)
        {
            InnerHandler = new Http11Handler { InnerHandler = new HttpClientHandler() },
        });
        _channel = GrpcChannel.ForAddress(ServerLocation.Current, new GrpcChannelOptions
        {
            HttpHandler = handler,
            MaxReceiveMessageSize = MaxMessageBytes,
        });
        _search = new Rpc.FeedSearch.FeedSearchClient(_channel);
        _subscriptions = new Rpc.Subscriptions.SubscriptionsClient(_channel);
        _feeds = new Rpc.Feeds.FeedsClient(_channel);
    }

    public Task<IImmutableList<SearchHit>> SearchAsync(string query, CancellationToken ct) =>
        CallAsync(async token =>
        {
            var response = await _search.SearchAsync(new Rpc.SearchRequest { Query = query, Count = 20 }, cancellationToken: token);
            return (IImmutableList<SearchHit>)response.Results.Select(r => new SearchHit(
                r.FeedUrl,
                r.Title,
                r.Description,
                r.Website,
                Uri.TryCreate(r.IconUrl, UriKind.Absolute, out var icon) ? icon : null,
                r.Topics.ToImmutableList(),
                r.Subscribers)).ToImmutableList();
        }, ct);

    public Task<FollowedSource> FollowAsync(string url, IEnumerable<string> topics, CancellationToken ct) =>
        CallAsync(async token =>
        {
            var request = new Rpc.AddSubscriptionRequest { Url = url };
            request.Topics.AddRange(topics);
            return ToSource(await _subscriptions.AddAsync(request, cancellationToken: token));
        }, ct);

    public Task<IImmutableList<FollowedSource>> ListAsync(CancellationToken ct) =>
        CallAsync(async token =>
        {
            var response = await _subscriptions.ListAsync(new Empty(), cancellationToken: token);
            return (IImmutableList<FollowedSource>)response.Subscriptions.Select(ToSource).ToImmutableList();
        }, ct);

    public Task UnfollowAsync(long subscriptionId, CancellationToken ct) =>
        CallAsync(async token =>
        {
            await _subscriptions.RemoveAsync(new Rpc.RemoveSubscriptionRequest { SubscriptionId = subscriptionId }, cancellationToken: token);
            return true;
        }, ct);

    public Task<FollowedSource> SetCategoryAsync(long subscriptionId, string categoryName, CancellationToken ct) =>
        CallAsync(async token => ToSource(await _subscriptions.SetCategoryAsync(
            new Rpc.SetCategoryRequest { SubscriptionId = subscriptionId, CategoryName = categoryName },
            cancellationToken: token)), ct);

    public Task<UpdatesResult> GetUpdatesAsync(int days, CancellationToken ct) =>
        CallAsync(async token =>
        {
            var response = await _feeds.GetUpdatesAsync(new Rpc.GetUpdatesRequest { Days = days }, cancellationToken: token);
            return ToResult(response);
        }, ct);

    private async Task<T> CallAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        try
        {
            return await Translate(call, ct);
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Unauthenticated)
        {
            // The access token may simply have expired. Refresh once, then retry the call.
            if (!await _auth.RefreshAsync(ct))
            {
                throw new SessionExpiredException();
            }

            try
            {
                return await Translate(call, ct);
            }
            catch (RpcException again) when (again.StatusCode == StatusCode.Unauthenticated)
            {
                throw new SessionExpiredException();
            }
        }
    }

    private static async Task<T> Translate<T>(Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        try
        {
            return await call(ct);
        }
        catch (RpcException ex) when (ex.StatusCode != StatusCode.Unauthenticated && ex.StatusCode != StatusCode.Cancelled)
        {
            var message = ex.StatusCode switch
            {
                StatusCode.Unavailable => "The server could not be reached. Check the server address and your connection.",
                StatusCode.NotFound or StatusCode.InvalidArgument or StatusCode.ResourceExhausted => ex.Status.Detail,
                _ => $"The server returned an error ({ex.StatusCode}).",
            };
            throw new ApiException(message, ex);
        }
    }

    private static FollowedSource ToSource(Rpc.Subscription s) =>
        new(s.SubscriptionId, s.Title, s.FeedUrl, s.CategoryName, s.CategoryIsAuto,
            Uri.TryCreate(s.IconUrl, UriKind.Absolute, out var icon) ? icon : null);

    private static UpdatesResult ToResult(Rpc.GetUpdatesResponse response)
    {
        var now = DateTimeOffset.UtcNow;
        var categoryNames = response.Categories.ToDictionary(c => c.CategoryId, c => c.Name);
        var feeds = response.Feeds.Select(f => new FeedSource(
            f.SubscriptionId, f.Title, f.FeedUrl, f.CategoryId,
            categoryNames.GetValueOrDefault(f.CategoryId, "General"))).ToImmutableList();
        var titles = feeds.ToDictionary(f => f.SubscriptionId, f => f.Title);

        ArticleItem Item(Rpc.FeedItem i)
        {
            var published = i.PublishedAt.ToDateTimeOffset();
            return new ArticleItem(
                i.ItemId,
                i.SubscriptionId,
                i.Title,
                i.SummaryIsHtml ? StripHtml(i.Summary) : i.Summary,
                titles.GetValueOrDefault(i.SubscriptionId, ""),
                Uri.TryCreate(i.Link, UriKind.Absolute, out var link) ? link : null,
                Uri.TryCreate(i.ImageUrl, UriKind.Absolute, out var image) ? image : null,
                published,
                AgeFormatter.FormatAge(now - published));
        }

        var stories = response.Categories
            .SelectMany(c => c.Stories.Select(s => new StoryData(
                s.StoryId,
                c.CategoryId,
                Item(s.Lead),
                s.Alternates.Select(Item).ToImmutableList(),
                s.PublishedAt.ToDateTimeOffset())))
            .OrderByDescending(s => s.Published)
            .ToImmutableList();

        return new UpdatesResult(
            feeds,
            stories,
            response.Errors.Select(e => $"{titles.GetValueOrDefault(e.SubscriptionId, e.FeedUrl)}: {e.Message}").ToImmutableList(),
            now);
    }

    private static string StripHtml(string html) =>
        System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(html, "<[^>]*>", " ")).Trim();

    public void Dispose() => _channel.Dispose();
}
