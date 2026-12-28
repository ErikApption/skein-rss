#pragma warning disable BL0016 // The fake JS runtime is not a component, so its interop calls need no guard.
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using SkeinRss.Data;
using SkeinRss.Reader;
using SkeinRss.Services.Feeds;

namespace SkeinRss.Tests.Unit;

public class AgeFormatterTests
{
    [Test]
    public void Refresh_updates_the_ages_of_a_tile_and_its_other_sources()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var other = new ArticleItem(2, 1, "T", "", "B", null, null, null, now.AddMinutes(-40), "10m");
        var tile = new StoryTile(1, "T", "", "A", null, null, null, now.AddMinutes(-30), "5m", "Dec 23, 2026", false, false, false, [other]);

        var refreshed = AgeFormatter.Refresh(tile, now);

        refreshed.Age.Should().Be("30m");
        refreshed.Alternates.Single().Age.Should().Be("40m");
        AgeFormatter.Refresh(refreshed, now).Should().BeSameAs(refreshed);
    }

    [TestCase(0, "1m")]
    [TestCase(5, "5m")]
    [TestCase(59, "59m")]
    [TestCase(60, "1h")]
    [TestCase(60 * 23, "23h")]
    [TestCase(60 * 24 * 3, "3d")]
    [TestCase(-10, "1m")]
    public void FormatAge_uses_the_largest_whole_unit(int minutes, string expected) =>
        AgeFormatter.FormatAge(TimeSpan.FromMinutes(minutes)).Should().Be(expected);
}

public class ReaderStateTests
{
    private static SavedArticle Article(long id) =>
        new(id, $"Title {id}", "Summary", "Source", null, "https://example.com/" + id, null, DateTimeOffset.UnixEpoch);

    [Test]
    public void MarkRead_marks_the_article_and_lists_it_as_recent_newest_first()
    {
        var state = new ReaderState();
        state.MarkRead(Article(1));
        state.MarkRead(Article(2));
        state.MarkRead(Article(1));

        state.IsRead(1).Should().BeTrue();
        state.IsRead(3).Should().BeFalse();
        state.Recent.Select(a => a.Id).Should().Equal(1, 2);
    }

    [Test]
    public void Recent_keeps_only_the_newest_fifty()
    {
        var state = new ReaderState();
        for (var i = 1; i <= ReaderState.MaxRecent + 10; i++)
        {
            state.MarkRead(Article(i));
        }

        state.Recent.Should().HaveCount(ReaderState.MaxRecent);
        state.Recent[0].Id.Should().Be(ReaderState.MaxRecent + 10);
    }

    [Test]
    public void ToggleReadLater_adds_then_removes()
    {
        var state = new ReaderState();

        state.ToggleReadLater(Article(7)).Should().BeTrue();
        state.IsReadLater(7).Should().BeTrue();
        state.ToggleReadLater(Article(7)).Should().BeFalse();
        state.IsReadLater(7).Should().BeFalse();
        state.ReadLater.Should().BeEmpty();
    }

    [Test]
    public void Json_round_trips_everything()
    {
        var state = new ReaderState();
        state.MarkRead(Article(1));
        state.MarkRead([5L, 6L]);
        state.ToggleReadLater(Article(2));

        var copy = new ReaderState();
        copy.Load(state.ToJson());

        copy.IsRead(1).Should().BeTrue();
        copy.IsRead(6).Should().BeTrue();
        copy.IsReadLater(2).Should().BeTrue();
        copy.Recent.Single().Title.Should().Be("Title 1");
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not json")]
    [TestCase("[1,2")]
    public void Load_starts_empty_for_missing_or_broken_input(string? json)
    {
        var state = new ReaderState();
        state.MarkRead(Article(1));

        state.Load(json);

        state.IsRead(1).Should().BeFalse();
        state.Recent.Should().BeEmpty();
    }

    [Test]
    public void Serialized_read_ids_are_capped_and_keep_the_newest()
    {
        var state = new ReaderState();
        state.MarkRead(Enumerable.Range(1, ReaderState.MaxRead + 100).Select(i => (long)i));

        var copy = new ReaderState();
        copy.Load(state.ToJson());

        copy.IsRead(ReaderState.MaxRead + 100).Should().BeTrue();
        copy.IsRead(1).Should().BeFalse();
    }
}

public class ReaderHelperTests
{
    [Test]
    public void StripHtml_removes_tags_and_decodes_entities() =>
        ReaderService.StripHtml("<p>Fish &amp; <b>chips</b></p>").Should().Be("Fish & chips");

    [TestCase("https://example.com/a", true)]
    [TestCase("http://example.com/a", true)]
    [TestCase("javascript:alert(1)", false)]
    [TestCase("data:text/html,<script>alert(1)</script>", false)]
    [TestCase("/relative/path", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void AbsoluteHttp_only_accepts_http_and_https(string? value, bool accepted) =>
        (ReaderService.AbsoluteHttp(value) is not null).Should().Be(accepted);
}

public class ReaderServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeAuth : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync() =>
            Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, "user-1"), new Claim(ClaimTypes.Email, "a@example.com")], "test"))));
    }

    /// <summary>An in-memory localStorage, shared by every service provider in one test.</summary>
    private sealed class FakeBrowser(string timeZone = "UTC") : IJSRuntime
    {
        public Dictionary<string, string> Storage { get; } = [];

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) => Run<TValue>(identifier, args);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            Run<TValue>(identifier, args);

        private ValueTask<TValue> Run<TValue>(string identifier, object?[]? args)
        {
            object? result = null;
            switch (identifier)
            {
                case "localStorage.getItem":
                    result = Storage.GetValueOrDefault((string)args![0]!);
                    break;
                case "localStorage.setItem":
                    Storage[(string)args![0]!] = (string)args[1]!;
                    break;
                case "localStorage.removeItem":
                    Storage.Remove((string)args![0]!);
                    break;
                case "skein.timeZone":
                    result = timeZone;
                    break;
            }

            return ValueTask.FromResult((TValue)result!);
        }
    }

    private sealed class FakeUpdates : IUpdatesService
    {
        public int Calls;
        public int LastDays;
        public bool FailNext;
        public Updates Data { get; set; } = new(Now.UtcDateTime, [], [], []);

        public Task<Updates> GetAsync(string userId, int days, CancellationToken ct)
        {
            Calls++;
            LastDays = days;
            if (FailNext)
            {
                FailNext = false;
                throw new InvalidOperationException("boom");
            }

            return Task.FromResult(Data);
        }
    }

    private static UpdatesItem Item(long id, long sub, string title, DateTimeOffset published, string summary = "", bool html = false, string? link = null) =>
        new(id, sub, title, link ?? $"https://example.com/{id}", summary, html, "", "", published.UtcDateTime);

    private static UpdatesFeed Feed(long id, string title, long category, string categoryName) =>
        new(id, title, $"https://{title.Replace(' ', '-')}.example/rss", "", $"https://{title.Replace(' ', '-')}.example/icon.png", category, categoryName, FeedId: 1000 + id);

    /// <summary>Two feeds in two categories. The Tech lead has an alternate from the News feed.</summary>
    private static Updates Sample() => new(
        Now.UtcDateTime,
        [Feed(1, "Tech Feed", 10, "Tech"), Feed(2, "News Feed", 20, "News")],
        [
            new UpdatesCategory(10, "Tech",
            [
                new UpdatesStory(100,
                    Item(100, 1, "Rust ships", Now.AddHours(-1), "A new release"),
                    [Item(101, 2, "Rust 1.99 released", Now.AddHours(-2))],
                    Now.AddHours(-1).UtcDateTime),
            ]),
            new UpdatesCategory(20, "News",
            [
                new UpdatesStory(200, Item(200, 2, "Election night", Now.AddHours(-20), "Results come in"), [], Now.AddHours(-20).UtcDateTime),
            ]),
        ],
        []);

    private sealed class Harness
    {
        public required FakeUpdates Updates { get; init; }
        public required FakeBrowser Browser { get; init; }
        public required ServiceProvider Provider { get; init; }
        public IReaderService Reader => Provider.GetRequiredService<IReaderService>();
        public IFeedUpdateNotifier Notifier => Provider.GetRequiredService<IFeedUpdateNotifier>();
        public required FakeStore Store { get; init; }

        /// <summary>A second circuit of the same user, as a second device would have.</summary>
        public IReaderService OtherDevice() => Provider.CreateScope().ServiceProvider.GetRequiredService<IReaderService>();
    }

    /// <summary>The server's copy of the reading state, in memory. Shared by every harness in a test that should see the same server.</summary>
    private sealed class FakeStore(Func<long, SavedArticle?> catalog) : IReaderStateStore
    {
        private readonly HashSet<long> _read = [];
        private readonly List<SavedArticle> _readLater = [];
        private readonly List<SavedArticle> _recent = [];

        /// <summary>What was recorded, in order: the interactions that would be rows on the server.</summary>
        public List<(InteractionKind Kind, long ItemId)> Calls { get; } = [];

        public Task<ReaderSnapshot> LoadAsync(string userId, CancellationToken ct) =>
            Task.FromResult(new ReaderSnapshot(_read.ToHashSet(), [.. _readLater], [.. _recent], _notInterested.ToHashSet()));

        public Task OpenAsync(string userId, long leadItemId, IReadOnlyCollection<long> otherItemIds, CancellationToken ct)
        {
            Calls.Add((InteractionKind.Opened, leadItemId));
            _read.Add(leadItemId);
            _markedRead.Remove(leadItemId);
            _recent.RemoveAll(a => a.Id == leadItemId);
            if (catalog(leadItemId) is { } article)
            {
                _recent.Insert(0, article);
            }

            return MarkReadAsync(userId, otherItemIds, ct);
        }

        public Task<IReadOnlyList<long>> MarkReadAsync(string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct)
        {
            var added = itemIds.Distinct().Where(id => !_read.Contains(id)).ToList();
            Calls.AddRange(added.Select(id => (InteractionKind.MarkedRead, id)));
            _read.UnionWith(added);
            _markedRead.UnionWith(added);
            return Task.FromResult<IReadOnlyList<long>>(added);
        }

        /// <summary>Items read only through "marked read" rows, which an undo can take back.</summary>
        private readonly HashSet<long> _markedRead = [];

        public Task<IReadOnlyList<long>> UndoMarkReadAsync(string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct)
        {
            var unread = itemIds.Where(_markedRead.Contains).ToList();
            _markedRead.ExceptWith(unread);
            _read.ExceptWith(unread);
            return Task.FromResult<IReadOnlyList<long>>(unread);
        }

        private readonly HashSet<long> _notInterested = [];

        public Task<IReadOnlyList<long>> UndoNotInterestedAsync(string userId, IReadOnlyCollection<long> itemIds, CancellationToken ct)
        {
            var unread = itemIds.Where(_notInterested.Contains).Where(id => !_markedRead.Contains(id)).ToList();
            _notInterested.ExceptWith(itemIds);
            _read.ExceptWith(unread);
            return Task.FromResult<IReadOnlyList<long>>(unread);
        }

        public Task NotInterestedAsync(string userId, long leadItemId, IReadOnlyCollection<long> otherItemIds, CancellationToken ct)
        {
            Calls.Add((InteractionKind.NotInterested, leadItemId));
            _notInterested.Add(leadItemId);
            _read.Add(leadItemId);
            _markedRead.Remove(leadItemId);
            return MarkReadAsync(userId, otherItemIds, ct);
        }

        public Task MarkSeenAsync(string userId, long itemId, CancellationToken ct)
        {
            if (!Calls.Contains((InteractionKind.Seen, itemId)))
            {
                Calls.Add((InteractionKind.Seen, itemId));
            }

            return Task.CompletedTask;
        }

        public Task<bool> ToggleReadLaterAsync(string userId, long itemId, CancellationToken ct)
        {
            var removed = _readLater.RemoveAll(a => a.Id == itemId) > 0;
            if (!removed && catalog(itemId) is { } article)
            {
                _readLater.Insert(0, article);
                Calls.Add((InteractionKind.SavedForLater, itemId));
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }

        public Task ImportAsync(string userId, ReaderSnapshot snapshot, CancellationToken ct)
        {
            _read.UnionWith(snapshot.Read);
            _readLater.AddRange(snapshot.ReadLater.Where(a => _readLater.All(b => b.Id != a.Id)));
            _recent.AddRange(snapshot.Recent.Where(a => _recent.All(b => b.Id != a.Id)));
            return Task.CompletedTask;
        }
    }

    /// <summary>The stories of the sample updates, by item id, as the saved lists show them.</summary>
    private static Func<long, SavedArticle?> CatalogOf(Updates updates)
    {
        var articles = updates.Categories
            .SelectMany(c => c.Stories)
            .SelectMany(s => s.Alternates.Prepend(s.Lead))
            .ToDictionary(
                i => i.ItemId,
                i => new SavedArticle(i.ItemId, i.Title, i.Summary, "Feed", null, i.Link ?? "", null, new DateTimeOffset(i.PublishedUtc, TimeSpan.Zero)));
        return articles.GetValueOrDefault;
    }

    private static FakeStore NewStore() => new(CatalogOf(Sample()));
    private static Harness Create(FakeBrowser? browser = null, FakeUpdates? updates = null, FakeStore? store = null)
    {
        browser ??= new FakeBrowser();
        updates ??= new FakeUpdates { Data = Sample() };
        var services = new ServiceCollection();
        services.AddSingleton<IUpdatesService>(updates);
        services.AddSingleton<IJSRuntime>(browser);
        services.AddSingleton<AuthenticationStateProvider>(new FakeAuth());
        services.AddSingleton<TimeProvider>(new FixedTime());
        services.AddLogging();
        services.AddSingleton<IFeedUpdateNotifier, FeedUpdateNotifier>();
        services.AddReader();
        store ??= new FakeStore(CatalogOf(updates.Data));
        services.AddSingleton<IReaderStateStore>(store);
        return new Harness { Updates = updates, Browser = browser, Provider = services.BuildServiceProvider(), Store = store };
    }

    private static Selection Kind(SelectionKind kind, long id = 0) => new(kind, id, kind.ToString());

    [Test]
    public async Task Sidebar_lists_all_then_categories_with_their_feeds()
    {
        var items = await Create().Reader.GetSidebarAsync(default);

        items.Select(i => (i.Kind, i.Title)).Should().Equal(
            (SelectionKind.All, "All"),
            (SelectionKind.Category, "News"),
            (SelectionKind.Feed, "News Feed"),
            (SelectionKind.Category, "Tech"),
            (SelectionKind.Feed, "Tech Feed"));
        items[2].IconUrl.Should().Be("https://News-Feed.example/icon.png");
        items[1].Href.Should().Be("category/20");
        items[2].Href.Should().Be("feed/2");
    }

    [Test]
    public async Task Today_is_newest_first_with_one_date_header_per_day_and_yesterday_named()
    {
        var h = Create();

        var tiles = await h.Reader.GetTilesAsync(Selection.Today, "", default);

        tiles.Select(t => t.Title).Should().Equal("Rust ships", "Election night");
        tiles.Select(t => t.ShowDateHeader).Should().Equal(true, true);
        tiles.Select(t => t.DateHeader).Should().Equal("Dec 23, 2026", "Yesterday");
        tiles[0].Age.Should().Be("1h");
        h.Updates.LastDays.Should().Be(7, "every list is cut from the same week-long load");
    }

    [Test]
    public async Task Stories_on_the_same_day_share_a_single_header()
    {
        var updates = new FakeUpdates { Data = Sample() };
        updates.Data = updates.Data with
        {
            Categories =
            [
                new UpdatesCategory(10, "Tech",
                [
                    new UpdatesStory(1, Item(1, 1, "First", Now.AddHours(-1)), [], Now.AddHours(-1).UtcDateTime),
                    new UpdatesStory(2, Item(2, 1, "Second", Now.AddHours(-3)), [], Now.AddHours(-3).UtcDateTime),
                ]),
            ],
        };

        var tiles = await Create(updates: updates).Reader.GetTilesAsync(Selection.Today, "", default);

        tiles.Select(t => t.ShowDateHeader).Should().Equal(true, false);
    }

    [Test]
    public async Task Day_headers_use_the_browser_time_zone()
    {
        // 2026-12-23 20:00 UTC is already Dec 24 in Tokyo.
        var updates = new FakeUpdates
        {
            Data = Sample() with
            {
                Categories = [new UpdatesCategory(10, "Tech", [new UpdatesStory(1, Item(1, 1, "Late", Now.AddHours(8)), [], Now.AddHours(8).UtcDateTime)])],
            },
        };

        var tiles = await Create(new FakeBrowser("Asia/Tokyo"), updates).Reader.GetTilesAsync(Selection.Today, "", default);

        tiles.Single().DateHeader.Should().Be("Dec 24, 2026");
    }

    [Test]
    public async Task Today_all_categories_and_feeds_share_one_load()
    {
        var h = Create();

        await h.Reader.GetTilesAsync(Selection.Today, "", default);
        await h.Reader.GetTilesAsync(Kind(SelectionKind.All), "", default);
        await h.Reader.GetTilesAsync(Kind(SelectionKind.Category, 20), "", default);
        await h.Reader.GetTilesAsync(Kind(SelectionKind.Feed, 2), "", default);
        await h.Reader.GetSidebarAsync(default);
        await h.Reader.GetNoticeAsync(default);

        h.Updates.Calls.Should().Be(1, "a feed page must never show a newer refresh than Today");
        h.Updates.LastDays.Should().Be(7);
    }

    [Test]
    public async Task Today_leaves_out_stories_older_than_a_day_which_stay_in_all_and_their_feed()
    {
        var updates = new FakeUpdates
        {
            Data = Sample() with
            {
                Categories =
                [
                    new UpdatesCategory(10, "Tech",
                    [
                        new UpdatesStory(1, Item(1, 1, "Fresh", Now.AddHours(-2)), [], Now.AddHours(-2).UtcDateTime),
                        new UpdatesStory(2, Item(2, 1, "Two days old", Now.AddHours(-30)), [], Now.AddHours(-30).UtcDateTime),
                    ]),
                ],
            },
        };
        var reader = Create(updates: updates).Reader;

        (await reader.GetTilesAsync(Selection.Today, "", default)).Select(t => t.Title).Should().Equal("Fresh");
        (await reader.GetTilesAsync(Kind(SelectionKind.All), "", default)).Select(t => t.Title).Should().Equal("Fresh", "Two days old");
        (await reader.GetTilesAsync(Kind(SelectionKind.Feed, 1), "", default)).Select(t => t.Title).Should().Equal("Fresh", "Two days old");
    }

    [Test]
    public async Task A_story_with_a_recent_source_is_in_today_with_its_older_sources()
    {
        // The lead was published yesterday morning; another outlet covered it an hour ago.
        var updates = new FakeUpdates
        {
            Data = Sample() with
            {
                Categories =
                [
                    new UpdatesCategory(10, "Tech",
                    [
                        new UpdatesStory(1,
                            Item(1, 1, "Rust ships", Now.AddHours(-30)),
                            [Item(2, 2, "Rust 1.99 released", Now.AddHours(-1))],
                            Now.AddHours(-1).UtcDateTime),
                    ]),
                ],
            },
        };

        var tile = (await Create(updates: updates).Reader.GetTilesAsync(Selection.Today, "", default)).Single();

        tile.Title.Should().Be("Rust ships");
        tile.Alternates.Single().Title.Should().Be("Rust 1.99 released");
    }

    [Test]
    public async Task Category_and_feed_selections_filter_stories()
    {
        var reader = Create().Reader;

        (await reader.GetTilesAsync(Kind(SelectionKind.Category, 20), "", default)).Select(t => t.Title)
            .Should().Equal("Election night");

        // Feed 2 only published an alternate of the Tech story, which still counts.
        (await reader.GetTilesAsync(Kind(SelectionKind.Feed, 2), "", default)).Select(t => t.Title)
            .Should().Equal("Rust ships", "Election night");
        (await reader.GetTilesAsync(Kind(SelectionKind.Feed, 1), "", default)).Select(t => t.Title)
            .Should().Equal("Rust ships");
    }

    [TestCase("rust", "Rust ships")]
    [TestCase("RESULTS COME", "Election night")]
    [TestCase("news feed", "Rust ships,Election night")]
    [TestCase("1.99", "Rust ships")]
    [TestCase("nothing like this", "")]
    public async Task Query_matches_titles_summaries_and_sources_in_any_case(string query, string expected)
    {
        var tiles = await Create().Reader.GetTilesAsync(Selection.Today, query, default);

        string.Join(",", tiles.Select(t => t.Title)).Should().Be(expected);
    }

    [Test]
    public async Task Tiles_describe_other_sources_of_the_same_story()
    {
        var tile = (await Create().Reader.GetTilesAsync(Selection.Today, "", default))[0];

        tile.HasAlternates.Should().BeTrue();
        tile.MoreSources.Should().Be("1 more source: News Feed");
        tile.Alternates.Single().Age.Should().Be("2h");
        tile.Source.Should().Be("Tech Feed");
    }

    [Test]
    public async Task Html_summaries_become_plain_text_and_unsafe_links_are_dropped()
    {
        var updates = new FakeUpdates
        {
            Data = Sample() with
            {
                Categories =
                [
                    new UpdatesCategory(10, "Tech",
                    [
                        new UpdatesStory(1,
                            Item(1, 1, "Odd", Now.AddHours(-1), "<p>Fish &amp; <b>chips</b></p>", html: true, link: "javascript:alert(1)"),
                            [], Now.AddHours(-1).UtcDateTime),
                    ]),
                ],
            },
        };

        var tile = (await Create(updates: updates).Reader.GetTilesAsync(Selection.Today, "", default)).Single();

        tile.Summary.Should().Be("Fish & chips");
        tile.Link.Should().BeNull();
    }

    [Test]
    public async Task Updates_are_loaded_once_until_invalidated()
    {
        var h = Create();

        await h.Reader.GetTilesAsync(Selection.Today, "", default);
        await h.Reader.GetTilesAsync(Selection.Today, "rust", default);
        await h.Reader.GetSidebarAsync(default);
        h.Updates.Calls.Should().Be(1);

        h.Reader.Invalidate();
        await h.Reader.GetTilesAsync(Selection.Today, "", default);
        h.Updates.Calls.Should().Be(2);
    }

    [Test]
    public async Task A_failed_load_is_not_cached()
    {
        var h = Create();
        h.Updates.FailNext = true;

        var failing = async () => await h.Reader.GetTilesAsync(Selection.Today, "", default);
        await failing.Should().ThrowAsync<InvalidOperationException>();

        (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Should().NotBeEmpty();
        h.Updates.Calls.Should().Be(2);
    }

    [Test]
    public async Task Notice_reports_failed_feeds()
    {
        var h = Create();
        (await h.Reader.GetNoticeAsync(default)).Should().BeEmpty();

        h.Reader.Invalidate();
        h.Updates.Data = Sample() with { Errors = [new UpdatesError(2, "https://x/rss", "HTTP 500")] };
        (await h.Reader.GetNoticeAsync(default)).Should().Be("News Feed: HTTP 500");

        h.Reader.Invalidate();
        h.Updates.Data = Sample() with { Errors = [new UpdatesError(1, "a", "x"), new UpdatesError(2, "b", "y")] };
        (await h.Reader.GetNoticeAsync(default)).Should().StartWith("2 feeds could not be refreshed");
    }

    [Test]
    public async Task Opening_a_story_marks_it_read_and_lists_it_under_recently_read()
    {
        var h = Create();
        var tile = (await h.Reader.GetTilesAsync(Selection.Today, "", default))[0];

        await h.Reader.MarkReadAsync(tile);

        (await h.Reader.GetTilesAsync(Selection.Today, "", default))[0].IsRead.Should().BeTrue();
        (await h.Reader.GetTilesAsync(Kind(SelectionKind.Recent), "", default)).Select(t => t.Title).Should().Equal("Rust ships");
    }

    [Test]
    public async Task Save_for_later_toggles_and_the_list_keeps_its_order()
    {
        var h = Create();
        var tiles = await h.Reader.GetTilesAsync(Selection.Today, "", default);

        (await h.Reader.ToggleReadLaterAsync(tiles[0])).Should().BeTrue();
        (await h.Reader.ToggleReadLaterAsync(tiles[1])).Should().BeTrue();

        var saved = await h.Reader.GetTilesAsync(Kind(SelectionKind.ReadLater), "", default);
        saved.Select(t => t.Title).Should().Equal("Election night", "Rust ships");
        saved.Should().OnlyContain(t => t.IsReadLater && !t.ShowDateHeader);

        (await h.Reader.ToggleReadLaterAsync(saved[0])).Should().BeFalse();
        (await h.Reader.GetTilesAsync(Kind(SelectionKind.ReadLater), "", default)).Select(t => t.Title).Should().Equal("Rust ships");
    }

    [Test]
    public async Task Opening_a_story_records_it_as_opened_and_its_other_sources_as_read()
    {
        var h = Create();
        var tile = (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships");
        await h.Reader.MarkReadAsync(tile);
        h.Store.Calls.Should().Equal((InteractionKind.Opened, 100L), (InteractionKind.MarkedRead, 101L));
    }
    [Test]
    public async Task Marking_read_without_opening_records_every_source_of_the_story_as_marked_read()
    {
        var h = Create();
        var tile = (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships");
        await h.Reader.MarkReadWithoutOpeningAsync(tile);
        h.Store.Calls.Should().Equal((InteractionKind.MarkedRead, 100L), (InteractionKind.MarkedRead, 101L));
    }
    [Test]
    public async Task Mark_all_read_records_only_what_is_not_read_yet()
    {
        var h = Create();
        var tiles = await h.Reader.GetTilesAsync(Selection.Today, "", default);
        await h.Reader.MarkReadAsync(tiles.Single(t => t.Title == "Rust ships"));
        h.Store.Calls.Clear();
        await h.Reader.MarkAllReadAsync(Selection.Today, "", default);
        h.Store.Calls.Should().Equal((InteractionKind.MarkedRead, 200L));
    }
    [Test]
    public async Task Seeing_a_story_is_recorded_without_marking_it_read()
    {
        var h = Create();
        await h.Reader.MarkSeenAsync(100);
        h.Store.Calls.Should().Equal((InteractionKind.Seen, 100L));
        (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Should().OnlyContain(t => !t.IsRead);
    }

    [Test]
    public async Task Not_interested_is_recorded_and_the_story_counts_as_read()
    {
        var h = Create();
        var tile = (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships");
        await h.Reader.NotInterestedAsync(tile);

        h.Store.Calls.Should().Equal((InteractionKind.NotInterested, 100L), (InteractionKind.MarkedRead, 101L));
        (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships").IsRead.Should().BeTrue();
    }

    [Test]
    public async Task A_story_marked_not_interested_is_flagged_and_taking_it_back_clears_the_flag()
    {
        var h = Create();
        var tile = (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships");
        await h.Reader.NotInterestedAsync(tile);
        var marked = (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships");
        marked.IsNotInterested.Should().BeTrue();

        var stillRead = await h.Reader.UndoNotInterestedAsync(marked);

        var back = (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships");
        back.IsNotInterested.Should().BeFalse();
        back.IsRead.Should().Be(stillRead);
        stillRead.Should().BeTrue("its other source was marked read along with it");
    }

    [Test]
    public async Task Undoing_mark_all_read_makes_the_stories_unread_again()
    {
        var h = Create();
        var marked = await h.Reader.MarkAllReadAsync(Selection.Today, "", default);
        marked.Should().NotBeEmpty();

        await h.Reader.UndoMarkAllReadAsync(marked);

        (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Should().OnlyContain(t => !t.IsRead);
    }

    [Test]
    public async Task Saving_a_story_is_recorded_as_saved_for_later()
    {
        var h = Create();
        var tile = (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships");
        await h.Reader.ToggleReadLaterAsync(tile);
        h.Store.Calls.Should().Equal((InteractionKind.SavedForLater, 100L));
    }    [Test]
    public async Task Mark_all_read_covers_what_the_current_filter_shows()
    {
        var h = Create();

        await h.Reader.MarkAllReadAsync(Kind(SelectionKind.Category, 20), "", default);

        var tiles = await h.Reader.GetTilesAsync(Selection.Today, "", default);
        tiles.Single(t => t.Title == "Election night").IsRead.Should().BeTrue();
        tiles.Single(t => t.Title == "Rust ships").IsRead.Should().BeFalse();
    }

    // ---- State on the server, shared by the user's devices ----
    [Test]
    public async Task State_is_kept_on_the_server_and_survives_a_new_circuit()
    {
        var store = NewStore();
        var first = Create(store: store);
        var tile = (await first.Reader.GetTilesAsync(Selection.Today, "", default))[0];
        await first.Reader.MarkReadAsync(tile);
        await first.Reader.ToggleReadLaterAsync(tile);
        first.Browser.Storage.Should().BeEmpty("nothing is kept in the browser any more");
        var second = Create(store: store);
        var again = (await second.Reader.GetTilesAsync(Selection.Today, "", default))[0];
        again.IsRead.Should().BeTrue();
        again.IsReadLater.Should().BeTrue();
    }
    [Test]
    public async Task State_an_older_version_kept_in_the_browser_moves_to_the_server_once()
    {
        var browser = new FakeBrowser();
        browser.Storage["skein-reader-user-1"] =
            """{"Read":[100],"ReadLater":[{"Id":200,"Title":"Election night","Summary":"","Source":"News Feed","SourceIcon":null,"Link":"https://example.com/200","ImageUrl":null,"Published":"2026-12-22T16:00:00+00:00","AccentColor":null}],"Recent":[]}""";
        var store = NewStore();
        var tiles = await Create(browser, store: store).Reader.GetTilesAsync(Selection.Today, "", default);
        tiles.Single(t => t.Title == "Rust ships").IsRead.Should().BeTrue();
        tiles.Single(t => t.Title == "Election night").IsReadLater.Should().BeTrue();
        browser.Storage.Should().BeEmpty("the browser copy is removed once the server has it");
        var onServer = await store.LoadAsync("user-1", default);
        onServer.Read.Should().Contain(100);
        onServer.ReadLater.Select(a => a.Id).Should().Equal(200);
    }
    [Test]
    public async Task A_story_is_read_as_a_whole_so_a_new_source_does_not_make_it_unread()
    {
        var store = NewStore();
        var first = Create(store: store);
        await first.Reader.MarkReadAsync((await first.Reader.GetTilesAsync(Selection.Today, "", default))[0]);
        // Later the other outlet's item leads the story. The story is the same one the user read.
        var updates = new FakeUpdates
        {
            Data = Sample() with
            {
                Categories =
                [
                    new UpdatesCategory(10, "Tech",
                    [
                        new UpdatesStory(1,
                            Item(101, 2, "Rust 1.99 released", Now.AddMinutes(-5)),
                            [Item(100, 1, "Rust ships", Now.AddHours(-1))],
                            Now.AddMinutes(-5).UtcDateTime),
                    ]),
                ],
            },
        };
        var tile = (await Create(store: store, updates: updates).Reader.GetTilesAsync(Selection.Today, "", default)).Single();
        tile.Title.Should().Be("Rust 1.99 released");
        tile.IsRead.Should().BeTrue();
    }
    /// <summary>Two devices of one user, both with the list loaded.</summary>
    private static async Task<(Harness Phone, IReaderService Laptop)> TwoDevicesAsync()
    {
        var phone = Create();
        var laptop = phone.OtherDevice();
        await phone.Reader.GetTilesAsync(Selection.Today, "", default);
        await laptop.GetTilesAsync(Selection.Today, "", default);
        return (phone, laptop);
    }
    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(20);
        }
        condition().Should().BeTrue("the other device should have heard about the change");
    }
    [Test]
    public async Task Reading_a_story_on_one_device_shows_it_read_on_the_other()
    {
        var (phone, laptop) = await TwoDevicesAsync();
        var raised = 0;
        laptop.StateChanged += () => raised++;
        await phone.Reader.MarkReadAsync((await phone.Reader.GetTilesAsync(Selection.Today, "", default))[0]);
        await WaitForAsync(() => raised == 1);
        (await laptop.GetTilesAsync(Selection.Today, "", default))[0].IsRead.Should().BeTrue();
        (await laptop.GetTilesAsync(Kind(SelectionKind.Recent), "", default)).Select(t => t.Title).Should().Equal("Rust ships");
    }
    [Test]
    public async Task Marking_all_read_on_one_device_shows_on_the_other()
    {
        var (phone, laptop) = await TwoDevicesAsync();
        var raised = 0;
        laptop.StateChanged += () => raised++;
        await phone.Reader.MarkAllReadAsync(Selection.Today, "", default);
        await WaitForAsync(() => raised == 1);
        (await laptop.GetTilesAsync(Selection.Today, "", default)).Should().OnlyContain(t => t.IsRead);
    }
    [Test]
    public async Task Saving_a_story_on_one_device_adds_it_to_read_later_on_the_other()
    {
        var (phone, laptop) = await TwoDevicesAsync();
        var raised = 0;
        laptop.StateChanged += () => raised++;
        await phone.Reader.ToggleReadLaterAsync((await phone.Reader.GetTilesAsync(Selection.Today, "", default))[0]);
        await WaitForAsync(() => raised == 1);
        (await laptop.GetTilesAsync(Kind(SelectionKind.ReadLater), "", default)).Select(t => t.Title).Should().Equal("Rust ships");
    }
    [Test]
    public async Task A_device_does_not_hear_about_its_own_changes()
    {
        var (phone, _) = await TwoDevicesAsync();
        var raised = 0;
        phone.Reader.StateChanged += () => raised++;
        await phone.Reader.MarkReadAsync((await phone.Reader.GetTilesAsync(Selection.Today, "", default))[0]);
        await Task.Delay(100);
        raised.Should().Be(0);
    }
    [Test]
    public async Task Another_users_changes_are_ignored()
    {
        var (phone, laptop) = await TwoDevicesAsync();
        var raised = 0;
        laptop.StateChanged += () => raised++;
        phone.Provider.GetRequiredService<IUserChangeNotifier>().Publish(new UserChange("someone-else", UserChangeKind.State, Guid.NewGuid()));
        await Task.Delay(100);
        raised.Should().Be(0);
    }    [Test]
    public async Task Following_a_source_on_one_device_refreshes_the_other()
    {
        var phone = Create();
        var laptop = phone.OtherDevice();
        await laptop.GetTilesAsync(Selection.Today, "", default);
        var sources = 0;
        var stories = 0;
        laptop.SourcesChanged += () => sources++;
        laptop.StoriesChanged += () => stories++;
        phone.Provider.GetRequiredService<IUserChangeNotifier>().Publish(new UserChange("user-1", UserChangeKind.Sources, Guid.NewGuid()));
        (sources, stories).Should().Be((1, 1));
        await laptop.GetTilesAsync(Selection.Today, "", default);
        phone.Updates.Calls.Should().Be(2, "the cached stories were dropped");
    }
    [Test]
    public async Task A_reconnecting_device_loads_the_state_it_missed()
    {
        var store = NewStore();
        var h = Create(store: store);
        await h.Reader.GetTilesAsync(Selection.Today, "", default);
        var raised = 0;
        h.Reader.StateChanged += () => raised++;
        await store.MarkReadAsync("user-1", [100], default);
        await h.Reader.RefreshStateAsync();
        raised.Should().Be(1);
        (await h.Reader.GetTilesAsync(Selection.Today, "", default))[0].IsRead.Should().BeTrue();
    }
    [Test]
    public async Task A_closed_circuit_stops_listening_for_other_devices()
    {
        var h = Create();
        var raised = 0;
        using (var scope = h.Provider.CreateScope())
        {
            var reader = scope.ServiceProvider.GetRequiredService<IReaderService>();
            reader.StateChanged += () => raised++;
            await reader.GetTilesAsync(Selection.Today, "", default);
        }
        h.Provider.GetRequiredService<IUserChangeNotifier>().Publish(new UserChange("user-1", UserChangeKind.State, Guid.NewGuid()));
        await Task.Delay(100);
        raised.Should().Be(0);
    }    // ---- Live updates ----

    [Test]
    public async Task New_items_in_a_followed_feed_drop_the_cache_and_tell_the_page()
    {
        var h = Create();
        var raised = 0;
        h.Reader.StoriesChanged += () => raised++;
        await h.Reader.GetTilesAsync(Selection.Today, "", default);

        h.Notifier.Notify([1001]);

        raised.Should().Be(1);
        await h.Reader.GetTilesAsync(Selection.Today, "", default);
        h.Updates.Calls.Should().Be(2, "the next read asks the server again");
    }

    [Test]
    public async Task New_items_in_feeds_the_user_does_not_follow_are_ignored()
    {
        var h = Create();
        var raised = 0;
        h.Reader.StoriesChanged += () => raised++;
        await h.Reader.GetTilesAsync(Selection.Today, "", default);

        h.Notifier.Notify([9999]);

        raised.Should().Be(0);
        await h.Reader.GetTilesAsync(Selection.Today, "", default);
        h.Updates.Calls.Should().Be(1);
    }

    [Test]
    public async Task A_closed_circuit_stops_listening()
    {
        var h = Create();
        var raised = 0;
        using (var scope = h.Provider.CreateScope())
        {
            var reader = scope.ServiceProvider.GetRequiredService<IReaderService>();
            reader.StoriesChanged += () => raised++;
            await reader.GetTilesAsync(Selection.Today, "", default);
        }

        h.Notifier.Notify([1001]);

        raised.Should().Be(0);
    }

    [Test]
    public async Task Marking_read_without_opening_keeps_it_out_of_recently_read()
    {
        var h = Create();
        var tile = (await h.Reader.GetTilesAsync(Selection.Today, "", default))[0];

        await h.Reader.MarkReadWithoutOpeningAsync(tile);

        (await h.Reader.GetTilesAsync(Selection.Today, "", default))[0].IsRead.Should().BeTrue();
        (await h.Reader.GetTilesAsync(Kind(SelectionKind.Recent), "", default)).Should().BeEmpty();
    }
}