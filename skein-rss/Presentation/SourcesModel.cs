using SkeinRss.Services.Api;
using Uno.Extensions.Authentication;

namespace SkeinRss.Presentation;

public partial record SourcesModel
{
    private readonly IRssApi _api;
    private readonly IFeedStore _store;
    private readonly INavigator _navigator;
    private readonly IDispatcher _dispatcher;

    public SourcesModel(IRssApi api, IFeedStore store, INavigator navigator, IDispatcher dispatcher)
    {
        _api = api;
        _store = store;
        _navigator = navigator;
        _dispatcher = dispatcher;
    }

    public string Title => "Follow sources";

    public IState<string> SearchText => State.Value(this, () => "");
    public IState<string> FeedUrl => State.Value(this, () => "");
    public IState<string> CategoryName => State.Value(this, () => "");
    public IState<string> Status => State.Value(this, () => "");
    public IState<FollowedSource> Selected => State<FollowedSource>.Empty(this);
    public IState<int> Revision => State.Value(this, () => 0);

    public IFeed<string> SelectedLabel => Selected.Select(s => s is null ? "Select a followed source to change or remove it." : $"{s.Title}  ({s.CategoryName})");

    /// <summary>Feeds matching the search text. A short delay avoids a request per keystroke.</summary>
    public IListFeed<SearchHit> Results => SearchText.SelectAsync(async (text, ct) =>
    {
        var query = text?.Trim() ?? "";
        if (query.Length < 2)
        {
            return ImmutableList<SearchHit>.Empty;
        }

        try
        {
            await Task.Delay(400, ct);
            return await _api.SearchAsync(query, ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException || ex is Grpc.Core.RpcException { StatusCode: Grpc.Core.StatusCode.Cancelled })
        {
            // The text changed, so a newer search replaces this one.
            return ImmutableList<SearchHit>.Empty;
        }
    }).AsListFeed();

    public IListFeed<FollowedSource> Following =>
        Revision.SelectAsync(async (_, ct) => await _api.ListAsync(ct)).AsListFeed();

    /// <summary>Follows a search result. Its Feedly topics decide the starting category.</summary>
    public async ValueTask FollowResult(SearchHit hit, CancellationToken ct) =>
        await FollowAsync(hit.FeedUrl, hit.Topics, ct);

    public async ValueTask FollowUrl(CancellationToken ct)
    {
        var url = (await FeedUrl)?.Trim() ?? "";
        if (url.Length == 0)
        {
            await Status.Update(_ => "Enter the address of a feed or of a site that has one.", ct);
            return;
        }

        if (!url.Contains("://", StringComparison.Ordinal))
        {
            url = "https://" + url;
        }

        if (await FollowAsync(url, [], ct))
        {
            await FeedUrl.Update(_ => "", ct);
        }
    }

    public ValueTask Pick(FollowedSource source, CancellationToken ct) =>
        Selected.Update(_ => source, ct);

    public async ValueTask Unfollow(CancellationToken ct)
    {
        var source = await Selected;
        if (source is null)
        {
            return;
        }

        await Guarded(async () =>
        {
            await _api.UnfollowAsync(source.SubscriptionId, ct);
            await Selected.Update(_ => null, ct);
            await Status.Update(_ => $"Unfollowed {source.Title}.", ct);
            await Changed(ct);
        }, ct);
    }

    public async ValueTask MoveToCategory(CancellationToken ct)
    {
        var source = await Selected;
        var category = (await CategoryName)?.Trim() ?? "";
        if (source is null || category.Length == 0)
        {
            await Status.Update(_ => "Select a followed source and enter a category name.", ct);
            return;
        }

        await Guarded(async () =>
        {
            var moved = await _api.SetCategoryAsync(source.SubscriptionId, category, ct);
            await Selected.Update(_ => moved, ct);
            await Status.Update(_ => $"{moved.Title} is now in {moved.CategoryName}.", ct);
            await Changed(ct);
        }, ct);
    }

    public async ValueTask Back(CancellationToken ct) =>
        await _dispatcher.NavigateOnUi(() => _navigator.NavigateBackAsync(this), ct);

    private async ValueTask<bool> FollowAsync(string url, IEnumerable<string> topics, CancellationToken ct)
    {
        var ok = false;
        await Guarded(async () =>
        {
            var followed = await _api.FollowAsync(url, topics, ct);
            await Status.Update(_ => $"Following {followed.Title} in {followed.CategoryName}.", ct);
            await Changed(ct);
            ok = true;
        }, ct);
        return ok;
    }

    /// <summary>Following changes the sidebar and the feed list. The main page reloads from the server.</summary>
    private async ValueTask Changed(CancellationToken ct)
    {
        _store.Invalidate();
        await Revision.Update(r => r + 1, ct);
    }

    private async ValueTask Guarded(Func<ValueTask> action, CancellationToken ct)
    {
        try
        {
            await action();
        }
        catch (ApiException ex)
        {
            await Status.Update(_ => ex.Message, ct);
        }
        catch (SessionExpiredException)
        {
            await Status.Update(_ => "Your session has expired. Go back and sign out, then sign in again.", ct);
        }
    }
}
