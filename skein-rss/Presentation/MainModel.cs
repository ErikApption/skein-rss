using SkeinRss.Services.Api;
using Uno.Extensions.Authentication;

namespace SkeinRss.Presentation;

public partial record MainModel
{
    private readonly IAuthenticationService _authentication;
    private readonly IFeedStore _store;
    private readonly INavigator _navigator;
    private readonly IDispatcher _dispatcher;

    public MainModel(IAuthenticationService authentication, IFeedStore store, INavigator navigator, IDispatcher dispatcher)
    {
        _authentication = authentication;
        _store = store;
        _navigator = navigator;
        _dispatcher = dispatcher;
    }

    /// <summary>What the list shows: Today, everything, a category, one feed, read later or recently read.</summary>
    public IState<Selection> Current => State.Value(this, () => Selection.Today);

    /// <summary>Text typed in the search box. Filters the loaded stories.</summary>
    public IState<string> Query => State.Value(this, () => "");

    /// <summary>Bumped whenever the data or the read state changes, so the feeds below reload.</summary>
    public IState<int> Revision => State.Value(this, () => 0);

    public IFeed<string> Heading => Current.Select(c => c.Title);

    public IFeed<string> Notice => Revision.SelectAsync(async (_, ct) =>
        await SignedIn(() => _store.GetNoticeAsync(ct), ""));

    public IListFeed<SidebarItem> Sidebar =>
        Revision.SelectAsync(async (_, ct) =>
            await SignedIn(() => _store.GetSidebarAsync(ct), ImmutableList<SidebarItem>.Empty)).AsListFeed();

    public IListFeed<StoryTile> Stories =>
        Feed.Combine(Current, Query, Revision)
            .SelectAsync(async (inputs, ct) =>
                await SignedIn(() => _store.GetTilesAsync(inputs.Item1, inputs.Item2, ct), ImmutableList<StoryTile>.Empty))
            .AsListFeed();

    /// <summary>
    /// Runs a server call. When the session can no longer be refreshed, goes to the login page instead of
    /// leaving the feed in an error state. Several feeds can hit this at once; only the first navigates.
    /// </summary>
    private async Task<T> SignedIn<T>(Func<Task<T>> load, T empty)
    {
        try
        {
            return await load();
        }
        catch (SessionExpiredException)
        {
            if (Interlocked.Exchange(ref _signingOut, 1) == 0)
            {
                await _dispatcher.NavigateOnUi(() => _navigator.NavigateViewModelAsync<LoginModel>(this, qualifier: Qualifiers.ClearBackStack));
            }

            return empty;
        }
    }

    private int _signingOut;

    public ValueTask ShowToday(CancellationToken ct) => Current.Update(_ => Selection.Today, ct);

    public ValueTask ShowReadLater(CancellationToken ct) =>
        Current.Update(_ => new Selection(SelectionKind.ReadLater, 0, "Read later"), ct);

    public ValueTask ShowRecent(CancellationToken ct) =>
        Current.Update(_ => new Selection(SelectionKind.Recent, 0, "Recently read"), ct);

    public ValueTask Select(SidebarItem item, CancellationToken ct) => Current.Update(_ => item.ToSelection(), ct);

    public async ValueTask Refresh(CancellationToken ct)
    {
        _store.Invalidate();
        await Revision.Update(r => r + 1, ct);
    }

    public async ValueTask Open(StoryTile tile, CancellationToken ct)
    {
        _store.MarkRead(tile);
        await Revision.Update(r => r + 1, ct);
        if (tile.Link is { } link)
        {
            await Windows.System.Launcher.LaunchUriAsync(link);
        }
    }

    public async ValueTask ToggleReadLater(StoryTile tile, CancellationToken ct)
    {
        _store.ToggleReadLater(tile);
        await Revision.Update(r => r + 1, ct);
    }

    public async ValueTask MarkAllRead(CancellationToken ct)
    {
        var selection = await Current ?? Selection.Today;
        var query = await Query ?? "";
        await _store.MarkAllReadAsync(selection, query, ct);
        await Revision.Update(r => r + 1, ct);
    }

    public async ValueTask FollowSources(CancellationToken ct) =>
        await _dispatcher.NavigateOnUi(() => _navigator.NavigateViewModelAsync<SourcesModel>(this), ct);

    public async ValueTask SignOut(CancellationToken ct)
    {
        await _authentication.LogoutAsync(_dispatcher, ct);
        await _dispatcher.NavigateOnUi(() => _navigator.NavigateViewModelAsync<LoginModel>(this, qualifier: Qualifiers.ClearBackStack), ct);
    }
}
