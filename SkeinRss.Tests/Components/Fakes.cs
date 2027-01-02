using SkeinRss.Reader;

namespace SkeinRss.Tests.Components;

/// <summary>A clock the test moves by hand. Its timers run only when the test calls <see cref="Advance"/>.</summary>
public sealed class ManualTime(DateTimeOffset start) : TimeProvider
{
    private readonly List<(TimerCallback Callback, object? State)> _timers = [];

    public DateTimeOffset Now { get; private set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = (callback, state);
        _timers.Add(timer);
        return new Handle(() => _timers.Remove(timer));
    }

    /// <summary>Moves the clock and fires every timer once.</summary>
    public void Advance(TimeSpan by)
    {
        Now += by;
        _timers.ToList().ForEach(t => t.Callback(t.State));
    }

    private sealed class Handle(Action remove) : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() => remove();
        public ValueTask DisposeAsync()
        {
            remove();
            return ValueTask.CompletedTask;
        }
    }
}

/// <summary>What the pages talk to, with canned data and a record of what was asked.</summary>
public sealed class FakeReader : IReaderService
{
    public event Action? SourcesChanged;
    public event Action? StoriesChanged;
    public event Action? StateChanged;
    public void RaiseStoriesChanged() => StoriesChanged?.Invoke();
    public void RaiseStateChanged() => StateChanged?.Invoke();
    public int StateRefreshes { get; private set; }

    public Task RefreshStateAsync()
    {
        StateRefreshes++;
        return Task.CompletedTask;
    }

    // ---- Reading ----
    public IReadOnlyList<SidebarItem> Sidebar { get; set; } = [];
    public Func<Selection, string, IReadOnlyList<StoryTile>> TileSource { get; set; } = (_, _) => [];
    public string Notice { get; set; } = "";
    public Exception? TilesError { get; set; }
    public Exception? SidebarError { get; set; }

    /// <summary>When set, loading tiles or the sidebar waits for it. Lets a test look at the loading state.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public List<(Selection Selection, string Query)> TileRequests { get; } = [];
    public int SidebarRequests { get; private set; }
    public int Invalidations { get; private set; }
    public List<StoryTile> MarkedRead { get; } = [];
    public List<StoryTile> Toggled { get; } = [];
    public List<StoryTile> MarkedReadUnopened { get; } = [];
    public Task MarkReadWithoutOpeningAsync(StoryTile tile)
    {
        MarkedReadUnopened.Add(tile);
        return Task.CompletedTask;
    }
    public List<(Selection Selection, string Query)> MarkAllCalls { get; } = [];
    public bool SaveResult { get; set; } = true;

    public async Task<IReadOnlyList<SidebarItem>> GetSidebarAsync(CancellationToken ct)
    {
        SidebarRequests++;
        if (Gate is not null)
        {
            await Gate.Task;
        }

        return SidebarError is null ? Sidebar : throw SidebarError;
    }

    public async Task<IReadOnlyList<StoryTile>> GetTilesAsync(Selection selection, string query, CancellationToken ct)
    {
        TileRequests.Add((selection, query));
        if (Gate is not null)
        {
            await Gate.Task;
        }

        return TilesError is null ? TileSource(selection, query) : throw TilesError;
    }

    public Task<string> GetNoticeAsync(CancellationToken ct) => Task.FromResult(Notice);

    public void Invalidate() => Invalidations++;

    public Task MarkReadAsync(StoryTile tile)
    {
        MarkedRead.Add(tile);
        return Task.CompletedTask;
    }

    public List<long> Seen { get; } = [];

    public Task MarkSeenAsync(long itemId)
    {
        Seen.Add(itemId);
        return Task.CompletedTask;
    }

    public Task<bool> ToggleReadLaterAsync(StoryTile tile)
    {
        Toggled.Add(tile);
        return Task.FromResult(SaveResult);
    }

    /// <summary>What "Mark all as read" says it marked.</summary>
    public IReadOnlyList<long> MarkAllResult { get; set; } = [1];
    public List<IReadOnlyCollection<long>> Undone { get; } = [];
    public List<StoryTile> NotInterested { get; } = [];

    public Task<IReadOnlyList<long>> MarkAllReadAsync(Selection selection, string query, CancellationToken ct)
    {
        MarkAllCalls.Add((selection, query));
        return Task.FromResult(MarkAllResult);
    }

    public Task UndoMarkAllReadAsync(IReadOnlyCollection<long> itemIds)
    {
        Undone.Add(itemIds);
        return Task.CompletedTask;
    }

    public Task NotInterestedAsync(StoryTile tile)
    {
        NotInterested.Add(tile);
        return Task.CompletedTask;
    }

    public List<StoryTile> Interested { get; } = [];

    /// <summary>What taking back "not interested" says about the story: still read or not.</summary>
    public bool StillReadAfterUndo { get; set; }

    public Task<bool> UndoNotInterestedAsync(StoryTile tile)
    {
        Interested.Add(tile);
        return Task.FromResult(StillReadAfterUndo);
    }

    // ---- Following ----
    public IReadOnlyList<SearchHit> SearchResults { get; set; } = [];
    public Exception? SearchError { get; set; }
    public List<string> Searches { get; } = [];
    public FeedPreview PreviewResult { get; set; } = new("https://feed.test/rss", "Feed", "https://feed.test", []);
    public Exception? PreviewError { get; set; }
    public List<string> Previews { get; } = [];
    public Task<FeedPreview> PreviewAsync(string url, CancellationToken ct)
    {
        Previews.Add(url);
        return PreviewError is null ? Task.FromResult(PreviewResult) : throw PreviewError;
    }
    public List<FollowedSource> Following { get; } = [];
    public Exception? FollowError { get; set; }
    public List<(string Url, IReadOnlyList<string> Topics)> Followed { get; } = [];
    public List<long> Unfollowed { get; } = [];

    public Task<IReadOnlyList<SearchHit>> SearchAsync(string query, CancellationToken ct)
    {
        Searches.Add(query);
        return SearchError is null ? Task.FromResult(SearchResults) : throw SearchError;
    }

    public Task<IReadOnlyList<FollowedSource>> ListFollowingAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FollowedSource>>([.. Following]);

    public Task<FollowedSource> FollowAsync(string url, IEnumerable<string> topics, CancellationToken ct)
    {
        if (FollowError is not null)
        {
            throw FollowError;
        }

        Followed.Add((url, [.. topics]));
        var added = new FollowedSource(100 + Following.Count, new Uri(url).Host, url, "News", true, null);
        Following.Add(added);
        SourcesChanged?.Invoke();
        return Task.FromResult(added);
    }

    public Task UnfollowAsync(long subscriptionId, CancellationToken ct)
    {
        Unfollowed.Add(subscriptionId);
        Following.RemoveAll(f => f.SubscriptionId == subscriptionId);
        SourcesChanged?.Invoke();
        return Task.CompletedTask;
    }

    public Task<FollowedSource> SetCategoryAsync(long subscriptionId, string categoryName, CancellationToken ct)
    {
        var index = Following.FindIndex(f => f.SubscriptionId == subscriptionId);
        Following[index] = Following[index] with { CategoryName = categoryName, CategoryIsAuto = false };
        SourcesChanged?.Invoke();
        return Task.FromResult(Following[index]);
    }

    public void RaiseSourcesChanged() => SourcesChanged?.Invoke();
}

/// <summary>Short ways to build the records the components show.</summary>
public static class Make
{
    public static readonly DateTimeOffset Published = new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

    public static ArticleItem Other(
        long id, string source, string title, string? icon = "https://icons.test/other.png", string? link = "https://other.test/story", string age = "2h") =>
        new(id, id, title, "", source, icon, link is null ? null : new Uri(link), null, Published, age);

    public static StoryTile Tile(
        long id = 1,
        string title = "Rust ships a new release",
        string source = "Tech Feed",
        string? icon = "https://icons.test/tech.png",
        string summary = "A summary of the release.",
        string? link = "https://tech.test/rust",
        string? image = "https://img.test/rust.jpg",
        bool isRead = false,
        bool isSaved = false,
        bool notInterested = false,
        bool header = false,
        string dateHeader = "Dec 23, 2026",
        params ArticleItem[] others) =>
        new(id, title, summary, source, icon,
            link is null ? null : new Uri(link),
            image is null ? null : new Uri(image),
            Published, "1h", dateHeader, header, isRead || notInterested, isSaved, others, IsNotInterested: notInterested);

    public static SidebarItem Category(long id, string title) => new(SelectionKind.Category, id, title, null, IsCategory: true);

    public static SidebarItem FeedItem(long id, string title, string? icon = null) => new(SelectionKind.Feed, id, title, icon, IsCategory: false);

    public static SidebarItem All() => new(SelectionKind.All, 0, "All", null, IsCategory: false);

    public static FollowedSource Source(long id, string title, string category = "News", bool auto = true, string? icon = "https://icons.test/s.png") =>
        new(id, title, $"https://{title.Replace(' ', '-').ToLowerInvariant()}.test/rss", category, auto, icon);

    public static SearchHit Hit(string title, string url, string description = "About it", string[]? topics = null, long subscribers = 0) =>
        new(url, title, description, "https://site.test", "https://icons.test/hit.png", topics ?? [], subscribers);
}
