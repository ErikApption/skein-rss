using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkeinRss.Options;
using SkeinRss.Services.Search;

namespace SkeinRss.Tests.Unit;

public class RssHubMatcherTests
{
    private const string Rules = """
        {
          "github.com": {
            "_name": "GitHub",
            ".": [
              { "title": "User Activities", "source": ["/:user"], "target": "/github/activity/:user" },
              { "title": "Repo Issues", "source": ["/:user/:repo/issues", "/:user/:repo/issues/:state?"], "target": "/github/issue/:user/:repo/:state?" },
              { "title": "Advisories", "source": ["/advisories", "/"], "target": "/github/advisor/data/:type?/:category?" },
              { "title": "Needs an id", "source": ["/"], "target": "/github/needs/:id" }
            ],
            "gist": [
              { "title": "Gist User", "source": ["/:user"], "target": "/github/gist/:user" }
            ]
          },
          "bbc.co.uk": {
            "_name": "BBC",
            "www": [
              { "title": "Topic", "source": ["/news/*path"], "target": "/bbc/:path{.+}?" }
            ]
          },
          "example.org": {
            "_name": "Example",
            "news": [
              { "title": "Class 24", "source": ["/list/?classid=24"], "target": "/example/24" },
              { "title": "Class 25", "source": ["/list/?classid=25"], "target": "/example/25" },
              { "title": "Any class", "source": ["/list/?classid=:id"], "target": "/example/class/:id" }
            ]
          }
        }
        """;

    private static RadarIndex Index()
    {
        using var document = JsonDocument.Parse(Rules);
        return RadarRules.Parse(document.RootElement);
    }

    private static string[] Routes(string url) => RadarRules.Find(Index(), new Uri(url)).Select(m => m.Route).ToArray();

    // ---- Rules ----

    [Test]
    public void A_page_gets_the_route_with_its_parameters_filled_in()
    {
        Routes("https://github.com/DIYgod").Should().Contain("/github/activity/DIYgod");
        Routes("https://github.com/DIYgod/RSSHub/issues").Should().Contain("/github/issue/DIYgod/RSSHub");
    }

    [Test]
    public void An_optional_parameter_that_is_present_is_used_and_one_that_is_absent_is_left_out()
    {
        Routes("https://github.com/DIYgod/RSSHub/issues/open").Should().Contain("/github/issue/DIYgod/RSSHub/open");
        Routes("https://github.com/advisories").Should().Contain("/github/advisor/data");
    }

    [Test]
    public void A_rule_whose_required_parameter_has_no_value_does_not_fit()
    {
        Routes("https://github.com/").Should().NotContain(r => r.StartsWith("/github/needs"));
    }

    [Test]
    public void A_trailing_slash_and_the_case_of_the_address_do_not_matter()
    {
        Routes("https://GitHub.com/DIYgod/").Should().Contain("/github/activity/DIYgod");
    }

    [Test]
    public void The_www_host_is_the_same_site_as_the_bare_domain()
    {
        Routes("https://www.github.com/DIYgod").Should().Contain("/github/activity/DIYgod");
    }

    [Test]
    public void A_subdomain_uses_only_the_rules_written_for_it()
    {
        Routes("https://gist.github.com/DIYgod").Should().Equal("/github/gist/DIYgod");
    }

    [Test]
    public void A_domain_with_a_two_part_suffix_is_recognised()
    {
        Routes("https://www.bbc.co.uk/news/technology").Should().Equal("/bbc/technology");
        Routes("https://www.bbc.co.uk/news/world/europe").Should().Equal("/bbc/world/europe");
    }

    [Test]
    public void A_wildcard_may_match_nothing()
    {
        Routes("https://www.bbc.co.uk/news/").Should().Equal("/bbc");
    }

    [Test]
    public void Query_values_in_a_pattern_must_match_and_can_be_captured()
    {
        Routes("https://news.example.org/list/?classid=24").Should().BeEquivalentTo("/example/24", "/example/class/24");
        Routes("https://news.example.org/list/?classid=25").Should().BeEquivalentTo("/example/25", "/example/class/25");
        Routes("https://news.example.org/list/?classid=26").Should().Equal("/example/class/26");
        Routes("https://news.example.org/list/").Should().BeEmpty();
    }

    [Test]
    public void A_fixed_query_pattern_ranks_above_a_captured_one()
    {
        Routes("https://news.example.org/list/?classid=24").First().Should().Be("/example/24");
    }

    [Test]
    public void The_most_specific_pattern_comes_first()
    {
        Routes("https://github.com/DIYgod/RSSHub/issues").Should().StartWith("/github/issue/DIYgod/RSSHub");
    }

    [Test]
    public void Unknown_sites_have_no_routes()
    {
        Routes("https://unknown.test/anything").Should().BeEmpty();
        Routes("https://github.com.evil.test/DIYgod").Should().BeEmpty();
    }

    // ---- Page addresses ----

    [TestCase("https://github.com/DIYgod", "github.com")]
    [TestCase("github.com/DIYgod", "github.com")]
    [TestCase("  github.com  ", "github.com")]
    public void Addresses_are_recognised_with_or_without_a_scheme(string text, string host)
    {
        RssHubMatcher.TryParsePage(text, out var page).Should().BeTrue();
        page.Host.Should().Be(host);
    }

    [TestCase("technology")]
    [TestCase("space news")]
    [TestCase("ftp://github.com/x")]
    [TestCase("localhost")]
    [TestCase("")]
    public void Plain_words_are_not_addresses(string text) => RssHubMatcher.TryParsePage(text, out _).Should().BeFalse();

    // ---- Matcher ----

    private sealed class RulesHandler(HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(Rules, Encoding.UTF8, "application/json") });
        }
    }

    private static RssHubMatcher Matcher(RulesHandler handler, string instance = "https://rsshub.app", IMemoryCache? cache = null) =>
        new(
            new HttpClient(handler),
            cache ?? new MemoryCache(new MemoryCacheOptions()),
            Microsoft.Extensions.Options.Options.Create(new FeedsOptions { RssHubUrl = instance }),
            NullLogger<RssHubMatcher>.Instance);

    [Test]
    public async Task A_match_points_at_the_configured_instance()
    {
        var matches = await Matcher(new RulesHandler(), "https://hub.example.com/").MatchAsync("github.com/DIYgod", CancellationToken.None);

        var match = matches.Should().ContainSingle(m => m.Route == "/github/activity/DIYgod").Subject;
        match.FeedUrl.Should().Be("https://hub.example.com/github/activity/DIYgod", "a trailing slash on the instance is not doubled");
        match.Title.Should().Be("GitHub - User Activities");
        match.Website.Should().Be("https://github.com/DIYgod");
    }

    [Test]
    public async Task The_route_patterns_are_downloaded_once()
    {
        var handler = new RulesHandler();
        var cache = new MemoryCache(new MemoryCacheOptions());

        await Matcher(handler, cache: cache).MatchAsync("github.com/a", CancellationToken.None);
        await Matcher(handler, cache: cache).MatchAsync("github.com/b", CancellationToken.None);

        handler.Requests.Should().Be(1);
    }

    [Test]
    public async Task Text_that_is_not_an_address_downloads_nothing()
    {
        var handler = new RulesHandler();

        var matches = await Matcher(handler).MatchAsync("technology", CancellationToken.None);

        matches.Should().BeEmpty();
        handler.Requests.Should().Be(0);
    }

    [Test]
    public async Task An_empty_instance_turns_the_suggestions_off()
    {
        var handler = new RulesHandler();

        var matches = await Matcher(handler, instance: "").MatchAsync("github.com/DIYgod", CancellationToken.None);

        matches.Should().BeEmpty();
        handler.Requests.Should().Be(0);
    }

    [Test]
    public async Task A_failed_download_gives_no_matches_and_is_not_retried_at_once()
    {
        var handler = new RulesHandler(HttpStatusCode.ServiceUnavailable);
        var cache = new MemoryCache(new MemoryCacheOptions());

        var first = await Matcher(handler, cache: cache).MatchAsync("github.com/DIYgod", CancellationToken.None);
        var second = await Matcher(handler, cache: cache).MatchAsync("github.com/DIYgod", CancellationToken.None);

        first.Should().BeEmpty();
        second.Should().BeEmpty();
        handler.Requests.Should().Be(1);
    }

    [Test]
    public async Task At_most_six_matches_are_offered()
    {
        var many = string.Join(",", Enumerable.Range(0, 10).Select(i =>
            $$"""{ "title": "T{{i}}", "source": ["/:a"], "target": "/many/{{i}}/:a" }"""));
        var rules = $$"""{ "many.test": { "_name": "Many", ".": [ {{many}} ] } }""";
        var handler = new InlineHandler(rules);
        var matcher = new RssHubMatcher(
            new HttpClient(handler),
            new MemoryCache(new MemoryCacheOptions()),
            Microsoft.Extensions.Options.Options.Create(new FeedsOptions()),
            NullLogger<RssHubMatcher>.Instance);

        var matches = await matcher.MatchAsync("many.test/x", CancellationToken.None);

        matches.Should().HaveCount(6);
    }

    private sealed class InlineHandler(string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
