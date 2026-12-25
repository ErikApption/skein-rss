#pragma warning disable BL0016 // The fake JS runtime is not a component, so its interop calls need no guard.
using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.JSInterop;
using SkeinRss.Data;
using SkeinRss.Reader;
using SkeinRss.Services.Analytics;
using SkeinRss.Services.Feeds;

namespace SkeinRss.Tests.Unit;

public class AgeFormatterTests
{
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
        public required FakeRecorder Recorder { get; init; }
    }

    private sealed class FakeRecorder : IInteractionRecorder
    {
        public List<(string UserId, InteractionKind Kind, long FeedItemId)> Calls { get; } = [];

        public Task RecordAsync(string userId, InteractionKind kind, IReadOnlyCollection<long> feedItemIds, CancellationToken ct)
        {
            Calls.AddRange(feedItemIds.Select(id => (userId, kind, id)));
            return Task.CompletedTask;
        }
    }

    private static Harness Create(FakeBrowser? browser = null, FakeUpdates? updates = null)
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
        var recorder = new FakeRecorder();
        services.AddSingleton<IInteractionRecorder>(recorder);
        return new Harness { Updates = updates, Browser = browser, Provider = services.BuildServiceProvider(), Recorder = recorder };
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
    public async Task Today_is_newest_first_with_one_date_header_per_day()
    {
        var h = Create();

        var tiles = await h.Reader.GetTilesAsync(Selection.Today, "", default);

        tiles.Select(t => t.Title).Should().Equal("Rust ships", "Election night");
        tiles.Select(t => t.ShowDateHeader).Should().Equal(true, true);
        tiles.Select(t => t.DateHeader).Should().Equal("Dec 23, 2026", "Dec 22, 2026");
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
    public async Task Opening_a_story_records_an_opened_interaction()
    {
        var h = Create();
        var tile = (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships");

        await h.Reader.MarkReadAsync(tile);

        var call = h.Recorder.Calls.Should().ContainSingle().Which;
        call.Kind.Should().Be(InteractionKind.Opened);
        call.UserId.Should().Be("user-1");
        call.FeedItemId.Should().Be(tile.Id);
    }

    [Test]
    public async Task Marking_read_without_opening_records_a_marked_read_interaction()
    {
        var h = Create();
        var tile = (await h.Reader.GetTilesAsync(Selection.Today, "", default)).Single(t => t.Title == "Rust ships");

        await h.Reader.MarkReadWithoutOpeningAsync(tile);

        h.Recorder.Calls.Should().ContainSingle().Which.Kind.Should().Be(InteractionKind.MarkedRead);
    }

    [Test]
    public async Task Mark_all_read_records_only_the_stories_not_read_yet()
    {
        var h = Create();
        var tiles = await h.Reader.GetTilesAsync(Selection.Today, "", default);
        await h.Reader.MarkReadAsync(tiles.Single(t => t.Title == "Rust ships"));
        h.Recorder.Calls.Clear();

        await h.Reader.MarkAllReadAsync(Selection.Today, "", default);

        h.Recorder.Calls.Select(c => (c.Kind, c.FeedItemId)).Should().Equal((InteractionKind.MarkedRead, 200L));
    }

    [Test]
    public async Task Mark_all_read_covers_what_the_current_filter_shows()
    {
        var h = Create();

        await h.Reader.MarkAllReadAsync(Kind(SelectionKind.Category, 20), "", default);

        var tiles = await h.Reader.GetTilesAsync(Selection.Today, "", default);
        tiles.Single(t => t.Title == "Election night").IsRead.Should().BeTrue();
        tiles.Single(t => t.Title == "Rust ships").IsRead.Should().BeFalse();
    }

    [Test]
    public async Task State_is_kept_in_the_browser_and_survives_a_new_circuit()
    {
        var browser = new FakeBrowser();
        var first = Create(browser);
        var tile = (await first.Reader.GetTilesAsync(Selection.Today, "", default))[0];
        await first.Reader.MarkReadAsync(tile);
        await first.Reader.ToggleReadLaterAsync(tile);

        browser.Storage.Keys.Should().ContainSingle().Which.Should().Be("skein-reader-user-1");

        var second = Create(browser);
        var again = (await second.Reader.GetTilesAsync(Selection.Today, "", default))[0];
        again.IsRead.Should().BeTrue();
        again.IsReadLater.Should().BeTrue();
    }

    // ---- Live updates ----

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