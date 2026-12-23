using System.Security.Claims;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.AspNetCore.Authorization;
using SkeinRss.Services.Feeds;
using Rpc = SkeinRss.Grpc;

namespace SkeinRss.GrpcServices;

[Authorize]
public class SubscriptionsService(ISubscriptionManager subscriptions) : Rpc.Subscriptions.SubscriptionsBase
{
    internal static string UserId(ServerCallContext context) =>
        context.GetHttpContext().User.FindFirstValue(OpenIddict.Abstractions.OpenIddictConstants.Claims.Subject)
        ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "Not signed in."));

    public override Task<Rpc.Subscription> Add(Rpc.AddSubscriptionRequest request, ServerCallContext context) =>
        Run(async () => ToMessage(await subscriptions.AddAsync(
            UserId(context), request.Url, request.Topics, request.Title, context.CancellationToken)));

    public override async Task<Rpc.ListSubscriptionsResponse> List(Empty request, ServerCallContext context)
    {
        var list = await subscriptions.ListAsync(UserId(context), context.CancellationToken);
        var response = new Rpc.ListSubscriptionsResponse();
        response.Subscriptions.AddRange(list.Select(ToMessage));
        return response;
    }

    public override async Task<Empty> Remove(Rpc.RemoveSubscriptionRequest request, ServerCallContext context)
    {
        await Run(async () =>
        {
            await subscriptions.RemoveAsync(UserId(context), request.SubscriptionId, context.CancellationToken);
            return true;
        });
        return new Empty();
    }

    public override Task<Rpc.Subscription> SetCategory(Rpc.SetCategoryRequest request, ServerCallContext context) =>
        Run(async () => ToMessage(await subscriptions.SetCategoryAsync(
            UserId(context), request.SubscriptionId, request.CategoryName, context.CancellationToken)));

    private static async Task<T> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (SubscriptionException ex)
        {
            var code = ex.Failure switch
            {
                SubscriptionFailure.InvalidArgument => StatusCode.InvalidArgument,
                SubscriptionFailure.LimitReached => StatusCode.ResourceExhausted,
                _ => StatusCode.NotFound,
            };
            throw new RpcException(new Status(code, ex.Message));
        }
    }

    private static Rpc.Subscription ToMessage(SubscriptionInfo s) => new()
    {
        SubscriptionId = s.SubscriptionId,
        FeedUrl = s.FeedUrl,
        Title = s.Title,
        SiteUrl = s.SiteUrl,
        IconUrl = s.IconUrl,
        CategoryId = s.CategoryId,
        CategoryName = s.CategoryName,
        CategoryIsAuto = s.CategoryIsAuto,
    };
}
