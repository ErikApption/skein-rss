using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using RssSmartfeed.Api.Services.Search;
using Rpc = RssSmartfeed.Api.Grpc;

namespace RssSmartfeed.Api.GrpcServices;

[Authorize]
public class FeedSearchService(IFeedSearchProvider provider) : Rpc.FeedSearch.FeedSearchBase
{
    public override async Task<Rpc.SearchResponse> Search(Rpc.SearchRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Query) || request.Query.Length > 200)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "query is required (max 200 characters)."));
        }

        var count = request.Count <= 0 ? 20 : Math.Min(request.Count, 50);
        IReadOnlyList<FeedSearchHit> hits;
        try
        {
            hits = await provider.SearchAsync(request.Query, count, context.CancellationToken);
        }
        catch (FeedSearchException ex)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, ex.Message));
        }

        var response = new Rpc.SearchResponse();
        response.Results.AddRange(hits.Select(h =>
        {
            var r = new Rpc.FeedSearchResult
            {
                FeedId = h.FeedId,
                FeedUrl = h.FeedUrl,
                Title = h.Title,
                Description = h.Description,
                Website = h.Website,
                IconUrl = h.IconUrl,
                Language = h.Language,
                Subscribers = h.Subscribers,
                Velocity = h.Velocity,
            };
            r.Topics.AddRange(h.Topics);
            return r;
        }));
        return response;
    }
}
