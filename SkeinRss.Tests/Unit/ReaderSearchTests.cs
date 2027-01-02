using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Reader;
using SkeinRss.Services.Feeds;
using SkeinRss.Services.Search;
using SkeinRss.Tests.Integration;

namespace SkeinRss.Tests.Unit;

/// <summary>Searching and previewing in <see cref="ReaderService"/>, with fake feed search, RSSHub and fetching.</summary>
public class ReaderSearchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeSearch : IFeedSearchProvider
    {
        public bool Fails { get; set; }
        public IReadOnlyList<FeedSearchHit> Hits { get; set; } = [];

        public Task<IReadOnlyList<FeedSearchHit>> SearchAsync(string query, int count, CancellationToken ct) =>
            Fails ? throw new FeedSearchException("Feed search is currently unavailable.") : Task.FromResult(Hits);
    }

    private sealed class FakeRssHub : IRssHubMatcher
    {
        public IReadOnlyList<RssHubMatch> Matches { get; set; } = [];
        public List<string> Queries { get; } = [];

        public Task<IReadOnlyList<RssHubMatch>> MatchAsync(string query, CancellationToken ct)
        {
            Queries.Add(query);
            return Task.FromResult(Matches);
        }
    }

    private static FeedSearchHit Found(string url) =>
        new($"feed/{url}", url, "Tech Review", "desc", "https://tech.test", "https://tech.test/icon.png", ["tech"], "en", 1000, 5);

    private static (ReaderService Reader, FakeSearch Search, FakeRssHub RssHub, FakeFeedFetcher Fetcher) Create()
    {
        var search = new FakeSearch();
        var rssHub = new FakeRssHub();
        var fetcher = new FakeFeedFetcher();
        var provider = new ServiceCollection()
            .AddSingleton<IFeedSearchProvider>(search)
            .AddSingleton<IRssHubMatcher>(rssHub)
            .AddSingleton<IFeedFetcher>(fetcher)
            .BuildServiceProvider();
        // Searching and previewing use only the scope factory and the clock.
        var reader = new ReaderService(
            provider.GetRequiredService<IServiceScopeFactory>(), null!, null!, null!, null!, null!, new FixedTime());
        return (reader, search, rssHub, fetcher);
    }

    private static RssHubMatch Generated(string route) =>
        new($"https://rsshub.app{route}", "GitHub - User Activities", route, "https://github.com/DIYgod");

    // ---- Search ----

    [Test]
    public async Task RSSHub_feeds_for_an_address_come_before_the_search_results()
    {
        var (reader, search, rssHub, _) = Create();
        search.Hits = [Found("https://tech.test/rss")];
        rssHub.Matches = [Generated("/github/activity/DIYgod")];

        var hits = await reader.SearchAsync("github.com/DIYgod", CancellationToken.None);

        hits.Select(h => h.FeedUrl).Should().Equal("https://rsshub.app/github/activity/DIYgod", "https://tech.test/rss");
        var generated = hits[0];
        generated.IsRssHub.Should().BeTrue();
        generated.IconUrl.Should().Be(SearchHit.RssHubIconUrl);
        generated.Title.Should().Be("GitHub - User Activities");
        generated.Website.Should().Be("https://github.com/DIYgod");
        hits[1].IsRssHub.Should().BeFalse();
        rssHub.Queries.Should().Equal("github.com/DIYgod");
    }

    [Test]
    public async Task RSSHub_feeds_are_still_offered_when_the_feed_search_is_down()
    {
        var (reader, search, rssHub, _) = Create();
        search.Fails = true;
        rssHub.Matches = [Generated("/github/activity/DIYgod")];

        var hits = await reader.SearchAsync("github.com/DIYgod", CancellationToken.None);

        hits.Should().ContainSingle().Which.IsRssHub.Should().BeTrue();
    }

    [Test]
    public async Task A_failed_search_with_nothing_from_RSSHub_is_reported()
    {
        var (reader, search, _, _) = Create();
        search.Fails = true;

        var search1 = () => reader.SearchAsync("space", CancellationToken.None);

        (await search1.Should().ThrowAsync<ReaderException>()).Which.Message.Should().Be("Feed search is currently unavailable.");
    }

    // ---- Preview ----

    private static ParsedFeed Feed(int items) =>
        new("Tech Review", "https://tech.test", null,
            Enumerable.Range(1, items)
                .Select(i => new ParsedItem($"g{i}", $"Headline {i}", $"https://tech.test/{i}", "", false, null, null, Now.UtcDateTime.AddHours(-i)))
                .ToList());

    [Test]
    public async Task A_preview_lists_the_address_and_the_first_fifteen_headlines_newest_first()
    {
        var (reader, _, _, fetcher) = Create();
        fetcher.Set("https://tech.test/rss", Feed(40));

        var preview = await reader.PreviewAsync("https://tech.test/rss", CancellationToken.None);

        preview.FeedUrl.Should().Be("https://tech.test/rss");
        preview.Title.Should().Be("Tech Review");
        preview.SiteUrl.Should().Be("https://tech.test");
        preview.Items.Should().HaveCount(ReaderService.PreviewItemCount).And.HaveCount(15);
        preview.Items[0].Should().Be(new PreviewItem("Headline 1", new Uri("https://tech.test/1"), "1h"));
    }

    [Test]
    public async Task A_preview_names_an_untitled_item_and_drops_a_link_that_is_not_http()
    {
        var (reader, _, _, fetcher) = Create();
        fetcher.Set("https://tech.test/rss", new ParsedFeed("Tech Review", null, null,
            [new ParsedItem("g", " ", "javascript:alert(1)", "", false, null, null, Now.UtcDateTime)]));

        var preview = await reader.PreviewAsync("https://tech.test/rss", CancellationToken.None);

        preview.Items.Should().ContainSingle().Which.Should().Match<PreviewItem>(i => i.Title == "(untitled)" && i.Link == null);
    }

    [Test]
    public async Task A_preview_of_a_feed_that_cannot_be_read_says_why()
    {
        var (reader, _, _, _) = Create();

        var preview = () => reader.PreviewAsync("https://missing.test/rss", CancellationToken.None);

        (await preview.Should().ThrowAsync<ReaderException>()).Which.Message.Should().Be("No RSS or Atom feed was found at this address.");
    }
}
