using RssSmartfeed.Services.Api;
using Uno.Extensions.Authentication;

namespace RssSmartfeed.Presentation;

public partial record MainModel
{
    private readonly IAuthenticationService _authentication;
    private readonly IFeedStore _store;
    private readonly INavigator _navigator;

    public MainModel(IAuthenticationService authentication, IFeedStore store, INavigator navigator)
    {
        _authentication = authentication;
        _store = store;
        _navigator = navigator;
    }

    /// <summary>What the list shows: Today, everything, a category, one feed, read later or recently read.</summary>
    public IState<Selection> Current => State.Value(this, () => Selection.Today);

    /// <summary>Text typed in the search box. Filters the loaded stories.</summary>
    public IState<string> Query => State.Value(this, () => "");

    /// <summary>Bumped whenever the data or the read state changes, so the feeds below reload.</summary>
    public IState<int> Revision => State.Value(this, () => 0);

    public IFeed<string> Heading => Current.Select(c => c.Title);

    public IFeed<string> Notice => Revision.SelectAsync(async (_, ct) => await _store.GetNoticeAsync(ct));

    public IListFeed<SidebarItem> Sidebar =>
        Revision.SelectAsync(async (_, ct) => await _store.GetSidebarAsync(ct)).AsListFeed();

    public IListFeed<StoryTile> Stories =>
        Feed.Combine(Current, Query, Revision)
            .SelectAsync(async (inputs, ct) => await _store.GetTilesAsync(inputs.Item1, inputs.Item2, ct))
            .AsListFeed();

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
        await _navigator.NavigateViewModelAsync<SourcesModel>(this);

    public async ValueTask SignOut(CancellationToken ct)
    {
        await _authentication.LogoutAsync(ct);
        await _navigator.NavigateViewModelAsync<LoginModel>(this, qualifier: Qualifiers.ClearBackStack);
    }
}
