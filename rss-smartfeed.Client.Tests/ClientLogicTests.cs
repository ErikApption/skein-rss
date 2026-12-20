using RssSmartfeed.Models;
using RssSmartfeed.Services.Api;
using RssSmartfeed.Services.Feeds;
using RssSmartfeed.Services.Server;
using RssSmartfeed.Services.State;

namespace RssSmartfeed.Client.Tests;

public class ServerUrlTests
{
    [TestCase("localhost:8080", "http://localhost:8080/")]
    [TestCase("127.0.0.1:5180", "http://127.0.0.1:5180/")]
    [TestCase("192.168.1.20:9000", "http://192.168.1.20:9000/")]
    [TestCase("rss.example.com", "https://rss.example.com/")]
    [TestCase("rss.example.com:8443", "https://rss.example.com:8443/")]
    [TestCase("https://rss.example.com:8443/api", "https://rss.example.com:8443/api/")]
    [TestCase("  http://host:80  ", "http://host/")]
    [TestCase("https://host/", "https://host/")]
    public void Normalize_accepts_host_port_and_urls(string input, string expected) =>
        ServerUrl.Normalize(input).Should().Be(expected);

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("ftp://host")]
    [TestCase("http://")]
    [TestCase("file:///c:/x")]
    public void Normalize_rejects_unusable_input(string? input) =>
        ServerUrl.Normalize(input).Should().BeNull();
}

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

public class FeedStoreTests
{
    private const long Tech = 1, News = 2;

    private sealed class FakeApi : IRssApi
    {
        public int Calls;
        public bool FailNext;
        public List<string> Errors { get; } = [];
        public IImmutableList<FeedSource> Feeds { get; set; } = [];
        public IImmutableList<StoryData> Stories { get; set; } = [];

        public Task<UpdatesResult> GetUpdatesAsync(int days, CancellationToken ct)
        {
            Calls++;
            if (FailNext)
            {
                FailNext = false;
                throw new ApiException("down");
            }

            var cutoff = DateTimeOffset.UtcNow.AddDays(-days);
            return Task.FromResult(new UpdatesResult(
                Feeds,
                Stories.Where(s => s.Published >= cutoff).ToImmutableList(),
                Errors.ToImmutableList(),
                DateTimeOffset.UtcNow));
        }

        public Task<IImmutableList<SearchHit>> SearchAsync(string query, CancellationToken ct) => throw new NotSupportedException();
        public Task<FollowedSource> FollowAsync(string url, IEnumerable<string> topics, CancellationToken ct) => throw new NotSupportedException();
        public Task<IImmutableList<FollowedSource>> ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task UnfollowAsync(long subscriptionId, CancellationToken ct) => throw new NotSupportedException();
        public Task<FollowedSource> SetCategoryAsync(long subscriptionId, string categoryName, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeLocal : ILocalState
    {
        public HashSet<long> Read { get; } = [];
        public List<SavedArticle> Later { get; } = [];
        public List<SavedArticle> Seen { get; } = [];

        public bool IsRead(long id) => Read.Contains(id);
        public bool IsReadLater(long id) => Later.Any(a => a.Id == id);
        public void MarkRead(SavedArticle article) { Read.Add(article.Id); Seen.Insert(0, article); }
        public void MarkRead(IEnumerable<long> ids) { foreach (var id in ids) Read.Add(id); }

        public bool ToggleReadLater(SavedArticle article)
        {
            if (Later.RemoveAll(a => a.Id == article.Id) > 0)
            {
                return false;
            }

            Later.Add(article);
            return true;
        }

        public IReadOnlyList<SavedArticle> ReadLater => Later;
        public IReadOnlyList<SavedArticle> Recent => Seen;
    }

    private static DateTimeOffset LocalNoon(int daysAgo) =>
        new(DateTime.Now.Date.AddDays(-daysAgo).AddHours(12), DateTimeOffset.Now.Offset);

    private static ArticleItem Item(long id, long sub, string title, string source, DateTimeOffset at, string summary = "") =>
        new(id, sub, title, summary, source, new Uri($"https://example.test/{id}"), null, at, "1h");

    /// <summary>
    /// Story 10: central bank news, reported by both feeds (lead from Tech Blog).
    /// Story 20: News Daily only. Story 30: Tech Blog only, from two days ago.
    /// </summary>
    private static (FakeApi Api, FakeLocal Local, FeedStore Store) Create()
    {
        var api = new FakeApi
        {
            Feeds =
            [
                new FeedSource(100, "Tech Blog", "https://tech.test/rss", Tech, "Technology"),
                new FeedSource(200, "News Daily", "https://news.test/rss", News, "News"),
            ],
            Stories =
            [
                new StoryData(10, Tech, Item(10, 100, "Central bank raises rates", "Tech Blog", LocalNoon(1).AddHours(1), "inflation"),
                    [Item(11, 200, "Rates go up at the central bank", "News Daily", LocalNoon(1))], LocalNoon(1).AddHours(1)),
                new StoryData(20, News, Item(20, 200, "Storm hits the coast", "News Daily", LocalNoon(1).AddHours(-2)),
                    [], LocalNoon(1).AddHours(-2)),
                new StoryData(30, Tech, Item(30, 100, "New phone announced", "Tech Blog", LocalNoon(2)),
                    [], LocalNoon(2)),
            ],
        };
        var local = new FakeLocal();
        return (api, local, new FeedStore(api, local));
    }

    private static Selection All => new(SelectionKind.All, 0, "All");

    [Test]
    public async Task Sidebar_lists_all_then_categories_with_their_feeds_indented()
    {
        var (_, _, store) = Create();

        var sidebar = await store.GetSidebarAsync(CancellationToken.None);

        sidebar.Select(s => (s.Kind, s.Title)).Should().Equal(
            (SelectionKind.All, "All"),
            (SelectionKind.Category, "News"),
            (SelectionKind.Feed, "News Daily"),
            (SelectionKind.Category, "Technology"),
            (SelectionKind.Feed, "Tech Blog"));
        sidebar.Where(s => s.Kind == SelectionKind.Feed).Should().OnlyContain(s => s.Indent > 0 && s.IsFeed);
        sidebar.Where(s => s.IsCategory).Should().OnlyContain(s => s.Indent == 0);
    }

    [Test]
    public async Task Tiles_are_newest_first_with_a_date_header_per_day()
    {
        var (_, _, store) = Create();

        var tiles = await store.GetTilesAsync(All, "", CancellationToken.None);

        tiles.Select(t => t.Id).Should().Equal(10, 20, 30);
        tiles.Select(t => t.ShowDateHeader).Should().Equal(true, false, true);
    }

    [Test]
    public async Task A_story_with_other_versions_shows_them_as_alternates()
    {
        var (_, _, store) = Create();

        var composite = (await store.GetTilesAsync(All, "", CancellationToken.None)).Single(t => t.Id == 10);

        composite.HasAlternates.Should().BeTrue();
        composite.Alternates.Should().ContainSingle().Which.Source.Should().Be("News Daily");
        composite.MoreSources.Should().Be("1 more source: News Daily");
    }

    [Test]
    public async Task Today_asks_for_one_day_and_other_views_for_a_week()
    {
        var (api, _, store) = Create();
        var fresh = DateTimeOffset.UtcNow.AddMinutes(-5);
        api.Stories =
        [
            new StoryData(40, Tech, Item(40, 100, "Fresh", "Tech Blog", fresh), [], fresh),
            new StoryData(50, Tech, Item(50, 100, "Three days old", "Tech Blog", fresh.AddDays(-3)), [], fresh.AddDays(-3)),
        ];

        var today = await store.GetTilesAsync(Selection.Today, "", CancellationToken.None);
        var all = await store.GetTilesAsync(All, "", CancellationToken.None);

        today.Select(t => t.Id).Should().Equal(40);
        all.Select(t => t.Id).Should().Equal(40, 50);
    }

    [Test]
    public async Task Category_view_shows_only_that_categorys_stories()
    {
        var (_, _, store) = Create();

        var tiles = await store.GetTilesAsync(new Selection(SelectionKind.Category, News, "News"), "", CancellationToken.None);

        tiles.Select(t => t.Id).Should().Equal(20);
    }

    [Test]
    public async Task Feed_view_includes_stories_where_the_feed_is_an_alternate()
    {
        var (_, _, store) = Create();

        var tiles = await store.GetTilesAsync(new Selection(SelectionKind.Feed, 200, "News Daily"), "", CancellationToken.None);

        tiles.Select(t => t.Id).Should().BeEquivalentTo([10L, 20L]);
    }

    [TestCase("storm", new[] { 20L })]
    [TestCase("INFLATION", new[] { 10L })]
    [TestCase("rates go up", new[] { 10L })]
    [TestCase("tech blog", new[] { 10L, 30L })]
    [TestCase("nothing matches", new long[0])]
    public async Task Search_matches_titles_summaries_and_sources_including_alternates(string query, long[] expected)
    {
        var (_, _, store) = Create();

        var tiles = await store.GetTilesAsync(All, query, CancellationToken.None);

        tiles.Select(t => t.Id).Should().BeEquivalentTo(expected);
    }

    [Test]
    public async Task Read_state_is_applied_to_tiles()
    {
        var (_, local, store) = Create();
        var tile = (await store.GetTilesAsync(All, "", CancellationToken.None)).First();

        store.MarkRead(tile);
        var after = (await store.GetTilesAsync(All, "", CancellationToken.None)).First();

        after.IsRead.Should().BeTrue();
        after.TitleOpacity.Should().BeLessThan(1);
        local.Seen.Should().ContainSingle().Which.Id.Should().Be(tile.Id);
    }

    [Test]
    public async Task Read_later_can_be_toggled_and_listed()
    {
        var (_, _, store) = Create();
        var tile = (await store.GetTilesAsync(All, "", CancellationToken.None)).First();

        store.ToggleReadLater(tile).Should().BeTrue();
        var saved = (await store.GetTilesAsync(All, "", CancellationToken.None)).First();
        var list = await store.GetTilesAsync(new Selection(SelectionKind.ReadLater, 0, "Read later"), "", CancellationToken.None);

        saved.ReadLaterLabel.Should().Be("Saved");
        list.Should().ContainSingle().Which.Title.Should().Be(tile.Title);
        store.ToggleReadLater(tile).Should().BeFalse();
    }

    [Test]
    public async Task Recently_read_lists_opened_stories_newest_first()
    {
        var (_, _, store) = Create();
        var tiles = await store.GetTilesAsync(All, "", CancellationToken.None);

        store.MarkRead(tiles[0]);
        store.MarkRead(tiles[1]);
        var recent = await store.GetTilesAsync(new Selection(SelectionKind.Recent, 0, "Recently read"), "", CancellationToken.None);

        recent.Select(t => t.Id).Should().Equal(tiles[1].Id, tiles[0].Id);
    }

    [Test]
    public async Task Mark_all_read_marks_only_the_visible_stories()
    {
        var (_, local, store) = Create();

        await store.MarkAllReadAsync(new Selection(SelectionKind.Category, News, "News"), "", CancellationToken.None);

        local.Read.Should().BeEquivalentTo([20L]);
    }

    [Test]
    public async Task Updates_are_cached_until_invalidated()
    {
        var (api, _, store) = Create();

        await store.GetTilesAsync(All, "", CancellationToken.None);
        await store.GetTilesAsync(All, "storm", CancellationToken.None);
        await store.GetSidebarAsync(CancellationToken.None);
        var callsBefore = api.Calls;
        store.Invalidate();
        await store.GetTilesAsync(All, "", CancellationToken.None);

        callsBefore.Should().Be(2, "one request for the week and one for today (the sidebar)");
        api.Calls.Should().Be(callsBefore + 1);
    }

    [Test]
    public async Task A_failed_load_is_not_cached()
    {
        var (api, _, store) = Create();
        api.FailNext = true;

        var first = () => store.GetTilesAsync(All, "", CancellationToken.None);
        await first.Should().ThrowAsync<ApiException>();
        var tiles = await store.GetTilesAsync(All, "", CancellationToken.None);

        tiles.Should().HaveCount(3);
    }

    [Test]
    public async Task Notice_summarizes_failed_feeds()
    {
        var (api, _, store) = Create();
        (await store.GetNoticeAsync(CancellationToken.None)).Should().BeEmpty();

        store.Invalidate();
        api.Errors.Add("Tech Blog: The server answered 500.");
        (await store.GetNoticeAsync(CancellationToken.None)).Should().Be("Tech Blog: The server answered 500.");

        store.Invalidate();
        api.Errors.Add("News Daily: timeout");
        (await store.GetNoticeAsync(CancellationToken.None)).Should().Contain("2 feeds could not be refreshed");
    }
}
