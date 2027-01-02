using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Data;
using SkeinRss.Services.Feeds;
using SkeinRss.Services.Search;

namespace SkeinRss.Reader;

/// <summary>
/// What the web UI reads and changes. Turns the server's updates into sidebar entries and story tiles,
/// applies the read state kept on the server, and wraps following and searching.
/// Changes made on another device of the same user arrive through <see cref="IUserChangeNotifier"/>.
/// One instance lives as long as the user's circuit.
/// </summary>
public interface IReaderService
{
    /// <summary>Raised after following, unfollowing or recategorizing, so the sidebar can reload.</summary>
    event Action? SourcesChanged;

    /// <summary>
    /// Raised when the server stored new items for a feed the user follows. The cached updates are already
    /// dropped, so the next read shows them. Raised on a background thread.
    /// </summary>
    event Action? StoriesChanged;

    /// <summary>
    /// Raised when another device of the user changed what is read or saved. The state is already updated, so the
    /// next read of the tiles shows it. Raised on a background thread.
    /// </summary>
    event Action? StateChanged;

    Task<IReadOnlyList<SidebarItem>> GetSidebarAsync(CancellationToken ct);
    Task<IReadOnlyList<StoryTile>> GetTilesAsync(Selection selection, string query, CancellationToken ct);

    /// <summary>Failed feeds from the last load, as a short message.</summary>
    Task<string> GetNoticeAsync(CancellationToken ct);

    /// <summary>Drops the cached updates so the next read asks the server again.</summary>
    void Invalidate();

    /// <summary>Loads the reading state from the server again, for example after the connection was lost.</summary>
    Task RefreshStateAsync();

    Task MarkReadAsync(StoryTile tile);

    /// <summary>Marks a story read without opening it. It does not join the recently read list.</summary>
    Task MarkReadWithoutOpeningAsync(StoryTile tile);
    /// <summary>Records that a story stayed on screen for 30 seconds. It does not change the reading state.</summary>
    Task MarkSeenAsync(long itemId);
    Task<bool> ToggleReadLaterAsync(StoryTile tile);
    /// <summary>Marks every story of the list read. Returns the items it marked, for <see cref="UndoMarkAllReadAsync"/>.</summary>
    Task<IReadOnlyList<long>> MarkAllReadAsync(Selection selection, string query, CancellationToken ct);

    /// <summary>Takes back a "mark all as read": the items it marked are unread again, unless opened since.</summary>
    Task UndoMarkAllReadAsync(IReadOnlyCollection<long> itemIds);

    /// <summary>The user is not interested in the story. It counts as read, and is recorded as a signal against it.</summary>
    Task NotInterestedAsync(StoryTile tile);

    /// <summary>Takes back "not interested". Returns whether the story is still read (another source was read).</summary>
    Task<bool> UndoNotInterestedAsync(StoryTile tile);

    /// <summary>
    /// Feeds for the text: matches of the feed search and, when the text is a page address, the feeds RSSHub can
    /// generate for it (first).
    /// </summary>
    Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct);

    /// <summary>Fetches a feed and lists its latest headlines, without following it.</summary>
    Task<FeedPreview> PreviewAsync(string url, CancellationToken ct);
    Task<IReadOnlyList<FollowedSource>> ListFollowingAsync(CancellationToken ct);
    Task<FollowedSource> FollowAsync(string url, IEnumerable<string> topics, CancellationToken ct);
    Task UnfollowAsync(long subscriptionId, CancellationToken ct);
    Task<FollowedSource> SetCategoryAsync(long subscriptionId, string categoryName, CancellationToken ct);
}

public sealed partial class ReaderService(
    IServiceScopeFactory scopes,
    CurrentUser user,
    ReaderStateStorage storage,
    IReaderStateStore store,
    IUserChangeNotifier changes,
    IFeedUpdateNotifier notifier,
    TimeProvider time) : IReaderService, IDisposable
{
    /// <summary>
    /// Every list is cut from one load of this many days, so Today, categories and feeds always show the same
    /// refresh and the same story groups.
    /// </summary>
    private const int WindowDays = 7;

    /// <summary>How many of a feed's latest headlines the preview lists.</summary>
    public const int PreviewItemCount = 15;

    /// <summary>Today shows stories with an item published this recently.</summary>
    public static readonly TimeSpan TodayWindow = TimeSpan.FromHours(24);

    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
    private static readonly CultureInfo DateCulture = CultureInfo.GetCultureInfo("en-US");

    private readonly object _gate = new();
    private (Task<ReaderUpdates> Task, DateTimeOffset Started) _cache;

    public event Action? SourcesChanged;
    public event Action? StoriesChanged;
    public event Action? StateChanged;

    /// <summary>Tells the other circuits of the user that this one made a change, and which one it was.</summary>
    private readonly Guid _origin = Guid.NewGuid();

    /// <summary>Changes and refreshes of the state take turns, so a refresh cannot undo a change made while it loads.</summary>
    private readonly SemaphoreSlim _stateLock = new(1, 1);
    private string? _userId;
    private bool _listeningToUser;

    /// <summary>The feeds of the last load. Updates to other feeds are not this user's business.</summary>
    private HashSet<long> _feedIds = [];
    private bool _listening;

    private ReaderState State => storage.State;

    // ---- Reading ---------------------------------------------------------------------------

    public async Task<IReadOnlyList<SidebarItem>> GetSidebarAsync(CancellationToken ct)
    {
        var updates = await GetAsync(ct);
        var items = new List<SidebarItem> { new(SelectionKind.All, 0, "All", null, IsCategory: false) };
        var categories = updates.Feeds
            .GroupBy(f => (f.CategoryId, f.CategoryName))
            .OrderBy(g => g.Key.CategoryName, StringComparer.CurrentCultureIgnoreCase);
        foreach (var category in categories)
        {
            items.Add(new SidebarItem(SelectionKind.Category, category.Key.CategoryId, category.Key.CategoryName, null, IsCategory: true));
            foreach (var feed in category.OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                items.Add(new SidebarItem(SelectionKind.Feed, feed.SubscriptionId, feed.Title, feed.IconUrl, IsCategory: false));
            }
        }

        return items;
    }

    public async Task<IReadOnlyList<StoryTile>> GetTilesAsync(Selection selection, string query, CancellationToken ct)
    {
        await EnsureStateAsync();

        IEnumerable<StoryData> stories;
        var byDate = true;
        switch (selection.Kind)
        {
            case SelectionKind.ReadLater:
                stories = State.ReadLater.Select(FromSaved);
                byDate = false;
                break;
            case SelectionKind.Recent:
                stories = State.Recent.Select(FromSaved);
                byDate = false;
                break;
            default:
                var updates = await GetAsync(ct);
                var todayStart = time.GetUtcNow() - TodayWindow;
                stories = selection.Kind switch
                {
                    // A story belongs to Today when any of its items is recent. Older sources stay in its card.
                    SelectionKind.Today => updates.Stories.Where(s => s.Published >= todayStart),
                    SelectionKind.Category => updates.Stories.Where(s => s.CategoryId == selection.Id),
                    SelectionKind.Feed => updates.Stories.Where(s =>
                        s.Lead.SubscriptionId == selection.Id || s.Alternates.Any(a => a.SubscriptionId == selection.Id)),
                    _ => updates.Stories,
                };
                break;
        }

        return ToTiles(Filter(stories, query), byDate);
    }

    public async Task<string> GetNoticeAsync(CancellationToken ct)
    {
        var updates = await GetAsync(ct);
        return updates.Errors.Count switch
        {
            0 => "",
            1 => updates.Errors[0],
            _ => $"{updates.Errors.Count} feeds could not be refreshed. Latest cached items are shown.",
        };
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _cache = default;
        }
    }

    public async Task RefreshStateAsync()
    {
        await _stateLock.WaitAsync();
        try
        {
            await storage.RefreshAsync();
        }
        finally
        {
            _stateLock.Release();
        }

        StateChanged?.Invoke();
    }

    public async Task MarkReadAsync(StoryTile tile)
    {
        await EnsureStateAsync();
        await ChangeStateAsync(
            userId => store.OpenAsync(userId, tile.Id, [.. tile.Alternates.Select(a => a.Id)], CancellationToken.None),
            () => State.MarkRead(ToSaved(tile), AllIds(tile)));
    }

    public async Task MarkReadWithoutOpeningAsync(StoryTile tile)
    {
        await EnsureStateAsync();
        await ChangeStateAsync(
            userId => store.MarkReadAsync(userId, AllIds(tile), CancellationToken.None),
            () => State.MarkRead(AllIds(tile)));
    }

    public async Task MarkSeenAsync(long itemId) =>
        await store.MarkSeenAsync(await user.RequireIdAsync(), itemId, CancellationToken.None);

    public async Task<bool> ToggleReadLaterAsync(StoryTile tile)
    {
        await EnsureStateAsync();
        var saved = false;
        await ChangeStateAsync(
            async userId => saved = await store.ToggleReadLaterAsync(userId, tile.Id, CancellationToken.None),
            () => State.SetReadLater(ToSaved(tile), saved));
        return saved;
    }

    public async Task<IReadOnlyList<long>> MarkAllReadAsync(Selection selection, string query, CancellationToken ct)
    {
        var tiles = await GetTilesAsync(selection, query, ct);
        var ids = tiles.SelectMany(AllIds).ToList();
        IReadOnlyList<long> marked = [];
        await ChangeStateAsync(
            async userId => marked = await store.MarkReadAsync(userId, ids, CancellationToken.None),
            () => State.MarkRead(ids));
        return marked;
    }

    public async Task UndoMarkAllReadAsync(IReadOnlyCollection<long> itemIds)
    {
        await EnsureStateAsync();
        IReadOnlyList<long> unread = [];
        await ChangeStateAsync(
            async userId => unread = await store.UndoMarkReadAsync(userId, itemIds, CancellationToken.None),
            () => State.MarkUnread(unread));
    }

    public async Task NotInterestedAsync(StoryTile tile)
    {
        await EnsureStateAsync();
        await ChangeStateAsync(
            userId => store.NotInterestedAsync(userId, tile.Id, [.. tile.Alternates.Select(a => a.Id)], CancellationToken.None),
            () =>
            {
                State.MarkRead(AllIds(tile));
                State.SetNotInterested(tile.Id, true);
            });
    }

    public async Task<bool> UndoNotInterestedAsync(StoryTile tile)
    {
        await EnsureStateAsync();
        var ids = AllIds(tile);
        IReadOnlyList<long> unread = [];
        await ChangeStateAsync(
            async userId => unread = await store.UndoNotInterestedAsync(userId, ids, CancellationToken.None),
            () =>
            {
                ids.ToList().ForEach(id => State.SetNotInterested(id, false));
                State.MarkUnread(unread);
            });
        return ids.Any(State.IsRead);
    }

    /// <summary>
    /// Saves a change on the server, applies it to this circuit's copy, and tells the user's other devices.
    /// The server goes first, so this circuit never shows state the server does not have.
    /// </summary>
    private async Task ChangeStateAsync(Func<string, Task> saveOnServer, Action applyHere)
    {
        var userId = await user.RequireIdAsync();
        await _stateLock.WaitAsync();
        try
        {
            await saveOnServer(userId);
            applyHere();
        }
        finally
        {
            _stateLock.Release();
        }

        changes.Publish(new UserChange(userId, UserChangeKind.State, _origin));
    }

    /// <summary>A story is read as a whole: its lead and every other source.</summary>
    private static IReadOnlyCollection<long> AllIds(StoryTile tile) =>
        [tile.Id, .. tile.Alternates.Select(a => a.Id)];

    /// <summary>Loads the state, and starts hearing about changes from the user's other devices.</summary>
    private async Task EnsureStateAsync()
    {
        await storage.EnsureLoadedAsync();
        await ListenToUserAsync();
    }

    private async Task ListenToUserAsync()
    {
        var userId = await user.RequireIdAsync();
        lock (_gate)
        {
            if (_listeningToUser)
            {
                return;
            }

            _userId = userId;
            _listeningToUser = true;
            changes.Changed += OnUserChanged;
        }
    }

    private void OnUserChanged(UserChange change)
    {
        if (change.UserId != _userId || change.Origin == _origin)
        {
            return;
        }

        if (change.Kind == UserChangeKind.State)
        {
            _ = RefreshStateQuietlyAsync();
            return;
        }

        // Another device changed what the user follows. The cached stories and the sidebar are out of date.
        Invalidate();
        SourcesChanged?.Invoke();
        StoriesChanged?.Invoke();
    }

    /// <summary>Runs on a change from another device, where nobody waits for the result and nobody can handle an error.</summary>
    private async Task RefreshStateQuietlyAsync()
    {
        try
        {
            await RefreshStateAsync();
        }
        catch (Exception)
        {
            // The next change or reconnect loads the state again.
        }
    }
    // ---- Following -------------------------------------------------------------------------

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        query = query.Trim();
        if (query.Length == 0 || query.Length > 200)
        {
            return [];
        }

        await using var scope = scopes.CreateAsyncScope();
        var provider = scope.ServiceProvider.GetRequiredService<IFeedSearchProvider>();

        // RSSHub only answers for page addresses. It runs beside the search, which can take a while.
        var rssHubTask = scope.ServiceProvider.GetRequiredService<IRssHubMatcher>().MatchAsync(query, ct);
        IReadOnlyList<SearchHit> found;
        string? searchError = null;
        try
        {
            found = (await provider.SearchAsync(query, 20, ct)).Select(ToHit).ToList();
        }
        catch (FeedSearchException ex)
        {
            found = [];
            searchError = ex.Message;
        }

        var rssHub = (await rssHubTask).Select(ToHit).ToList();
        if (searchError is not null && rssHub.Count == 0)
        {
            throw new ReaderException(searchError);
        }

        // Feeds RSSHub can make for the page come first: the user typed that page.
        return [.. rssHub, .. found];
    }

    private static SearchHit ToHit(FeedSearchHit h) =>
        new(h.FeedUrl, h.Title, h.Description, h.Website, NullIfEmpty(h.IconUrl), h.Topics, h.Subscribers);

    private static SearchHit ToHit(RssHubMatch m) =>
        new(m.FeedUrl, m.Title, $"Generated by RSSHub for {m.Website}", m.Website, SearchHit.RssHubIconUrl, [], 0, IsRssHub: true);

    public async Task<FeedPreview> PreviewAsync(string url, CancellationToken ct)
    {
        if (url.Length > 2000)
        {
            throw new ReaderException("The feed address is too long.");
        }

        await using var scope = scopes.CreateAsyncScope();
        try
        {
            var found = await scope.ServiceProvider.GetRequiredService<IFeedFetcher>().DiscoverAsync(url, ct);
            var now = time.GetUtcNow();
            return new FeedPreview(
                found.FeedUrl,
                found.Feed.Title,
                found.Feed.SiteUrl,
                found.Feed.Items
                    .Take(PreviewItemCount)
                    .Select(i => new PreviewItem(
                        string.IsNullOrWhiteSpace(i.Title) ? "(untitled)" : i.Title,
                        AbsoluteHttp(i.Link),
                        AgeFormatter.FormatAge(now - new DateTimeOffset(DateTime.SpecifyKind(i.PublishedUtc, DateTimeKind.Utc)))))
                    .ToList());
        }
        catch (FeedFetchException ex)
        {
            throw new ReaderException(ex.Message, ex);
        }
    }

    public async Task<IReadOnlyList<FollowedSource>> ListFollowingAsync(CancellationToken ct)
    {
        var userId = await user.RequireIdAsync();
        await using var scope = scopes.CreateAsyncScope();
        var list = await scope.ServiceProvider.GetRequiredService<ISubscriptionManager>().ListAsync(userId, ct);
        return list.Select(ToSource).ToList();
    }

    public async Task<FollowedSource> FollowAsync(string url, IEnumerable<string> topics, CancellationToken ct)
    {
        var added = await ManageAsync((userId, m, token) => m.AddAsync(userId, url, topics, null, token), ct);
        await ChangedAsync();
        return ToSource(added);
    }

    public async Task UnfollowAsync(long subscriptionId, CancellationToken ct)
    {
        await ManageAsync(async (userId, m, token) =>
        {
            await m.RemoveAsync(userId, subscriptionId, token);
            return true;
        }, ct);
        await ChangedAsync();
    }

    public async Task<FollowedSource> SetCategoryAsync(long subscriptionId, string categoryName, CancellationToken ct)
    {
        var moved = await ManageAsync((userId, m, token) => m.SetCategoryAsync(userId, subscriptionId, categoryName, token), ct);
        await ChangedAsync();
        return ToSource(moved);
    }

    private async Task<T> ManageAsync<T>(Func<string, ISubscriptionManager, CancellationToken, Task<T>> action, CancellationToken ct)
    {
        var userId = await user.RequireIdAsync();
        await using var scope = scopes.CreateAsyncScope();
        try
        {
            return await action(userId, scope.ServiceProvider.GetRequiredService<ISubscriptionManager>(), ct);
        }
        catch (SubscriptionException ex)
        {
            throw new ReaderException(ex.Message, ex);
        }
    }

    private async Task ChangedAsync()
    {
        Invalidate();
        SourcesChanged?.Invoke();
        changes.Publish(new UserChange(await user.RequireIdAsync(), UserChangeKind.Sources, _origin));
    }

    // ---- Updates ---------------------------------------------------------------------------

    private Task<ReaderUpdates> GetAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            var entry = _cache;
            if (entry.Task is not null && now - entry.Started > CacheLifetime)
            {
                entry = default;
            }

            if (entry.Task is null)
            {
                // The shared task must not be cancelled by one caller.
                var task = LoadAsync();
                _cache = (task, now);

                // Failures are not cached, so the next read asks the server again.
                _ = task.ContinueWith(
                    t =>
                    {
                        lock (_gate)
                        {
                            if (ReferenceEquals(_cache.Task, t))
                            {
                                _cache = default;
                            }
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
                entry = (task, now);
            }

            return entry.Task.WaitAsync(ct);
        }
    }

    private async Task<ReaderUpdates> LoadAsync()
    {
        var userId = await user.RequireIdAsync();
        await ListenToUserAsync();
        lock (_gate)
        {
            if (!_listening)
            {
                notifier.FeedsUpdated += OnFeedsUpdated;
                _listening = true;
            }
        }
        await using var scope = scopes.CreateAsyncScope();
        var updates = await scope.ServiceProvider.GetRequiredService<IUpdatesService>().GetAsync(userId, WindowDays, CancellationToken.None);
        lock (_gate)
        {
            _feedIds = [.. updates.Feeds.Select(f => f.FeedId)];
        }
        return ToResult(updates);
    }

    private void OnFeedsUpdated(IReadOnlyCollection<long> feedIds)
    {
        lock (_gate)
        {
            // A load still running reads the items after the refresh that raised this, so it has them already.
            if (_cache.Task is { IsCompleted: false } || !feedIds.Any(_feedIds.Contains))
            {
                return;
            }
            _cache = default;
        }
        StoriesChanged?.Invoke();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_listeningToUser)
            {
                changes.Changed -= OnUserChanged;
                _listeningToUser = false;
            }

            if (_listening)
            {
                notifier.FeedsUpdated -= OnFeedsUpdated;
                _listening = false;
            }
        }
    }

    private ReaderUpdates ToResult(Updates updates)
    {
        var now = time.GetUtcNow();
        var sources = updates.Feeds.Select(f => new FeedSource(
            f.SubscriptionId,
            f.Title,
            f.FeedUrl,
            IconOrFavicon(f.IconUrl, f.SiteUrl),
            f.CategoryId,
            f.CategoryName)).ToList();
        var byId = updates.Feeds.ToDictionary(f => f.SubscriptionId);

        ArticleItem Item(UpdatesItem i)
        {
            var feed = byId.GetValueOrDefault(i.SubscriptionId);
            var published = new DateTimeOffset(DateTime.SpecifyKind(i.PublishedUtc, DateTimeKind.Utc));
            return new ArticleItem(
                i.ItemId,
                i.SubscriptionId,
                i.Title,
                i.SummaryIsHtml ? StripHtml(i.Summary) : i.Summary,
                feed?.Title ?? "",
                IconOrFavicon(feed?.IconUrl, feed?.SiteUrl),
                AbsoluteHttp(i.Link),
                AbsoluteHttp(i.ImageUrl),
                published,
                AgeFormatter.FormatAge(now - published),
                feed?.AccentColor);
        }

        var stories = updates.Categories
            .SelectMany(c => c.Stories.Select(s => new StoryData(
                s.StoryId,
                c.CategoryId,
                Item(s.Lead),
                s.Alternates.Select(Item).ToList(),
                new DateTimeOffset(DateTime.SpecifyKind(s.PublishedUtc, DateTimeKind.Utc)))))
            .OrderByDescending(s => s.Published)
            .ToList();

        var errors = updates.Errors
            .Select(e => $"{(byId.TryGetValue(e.SubscriptionId, out var f) ? f.Title : e.FeedUrl)}: {e.Message}")
            .ToList();

        return new ReaderUpdates(sources, stories, errors, now);
    }

    // ---- Tiles -----------------------------------------------------------------------------

    private static IEnumerable<StoryData> Filter(IEnumerable<StoryData> stories, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return stories;
        }

        var q = query.Trim();

        bool Matches(ArticleItem a) =>
            a.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || a.Summary.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || a.Source.Contains(q, StringComparison.CurrentCultureIgnoreCase);

        return stories.Where(s => Matches(s.Lead) || s.Alternates.Any(Matches));
    }

    /// <summary>Saved lists keep the order the user made them in. Everything else is newest first with day headers.</summary>
    private IReadOnlyList<StoryTile> ToTiles(IEnumerable<StoryData> stories, bool byDate)
    {
        var now = time.GetUtcNow();
        var zone = storage.TimeZone;
        var yesterday = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime).AddDays(-1);
        var tiles = new List<StoryTile>();
        DateOnly? previousDay = null;

        foreach (var story in byDate ? stories.OrderByDescending(s => s.Published) : stories)
        {
            var lead = story.Lead;
            var local = TimeZoneInfo.ConvertTime(lead.Published, zone);
            var day = DateOnly.FromDateTime(local.DateTime);

            tiles.Add(new StoryTile(
                lead.Id,
                lead.Title,
                lead.Summary,
                lead.Source,
                lead.SourceIcon,
                lead.Link,
                lead.ImageUrl,
                lead.Published,
                AgeFormatter.FormatAge(now - lead.Published),
                day == yesterday ? "Yesterday" : local.ToString("MMM d, yyyy", DateCulture),
                byDate && previousDay != day,
                State.IsRead(lead.Id) || story.Alternates.Any(a => State.IsRead(a.Id)),
                State.IsReadLater(lead.Id),
                story.Alternates.Select(a => a with { Age = AgeFormatter.FormatAge(now - a.Published) }).ToList(),
                lead.AccentColor,
                State.IsNotInterested(lead.Id) || story.Alternates.Any(a => State.IsNotInterested(a.Id))));
            previousDay = day;
        }

        return tiles;
    }

    private static StoryData FromSaved(SavedArticle a)
    {
        var item = new ArticleItem(
            a.Id,
            0,
            a.Title,
            a.Summary,
            a.Source,
            a.SourceIcon,
            AbsoluteHttp(a.Link),
            AbsoluteHttp(a.ImageUrl),
            a.Published,
            "",
            a.AccentColor);
        return new StoryData(a.Id, 0, item, [], a.Published);
    }

    private static SavedArticle ToSaved(StoryTile t) =>
        new(t.Id, t.Title, t.Summary, t.Source, t.SourceIcon, t.Link?.AbsoluteUri ?? "", t.ImageUrl?.AbsoluteUri, t.Published, t.AccentColor);

    private static FollowedSource ToSource(SubscriptionInfo s) =>
        new(s.SubscriptionId, s.Title, s.FeedUrl, s.CategoryName, s.CategoryIsAuto, IconOrFavicon(s.IconUrl, s.SiteUrl));

    // ---- Helpers ---------------------------------------------------------------------------

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    internal static string? IconOrFavicon(string? iconUrl, string? siteUrl) => FeedIcons.Resolve(iconUrl, siteUrl);

    /// <summary>Only http(s) links and images are shown. A feed could otherwise inject javascript: or data: URLs.</summary>
    internal static Uri? AbsoluteHttp(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri : null;

    internal static string StripHtml(string html) =>
        Whitespace().Replace(WebUtility.HtmlDecode(HtmlTag().Replace(html, " ")), " ").Trim();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex HtmlTag();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
