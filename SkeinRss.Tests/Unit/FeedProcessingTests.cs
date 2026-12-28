using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using SkeinRss.Options;
using SkeinRss.Services.Feeds;

namespace SkeinRss.Tests.Unit;

public class NetworkGuardTests
{
    [TestCase("127.0.0.1", false)]
    [TestCase("10.1.2.3", false)]
    [TestCase("172.16.0.1", false)]
    [TestCase("192.168.1.1", false)]
    [TestCase("169.254.169.254", false)]
    [TestCase("100.64.0.1", false)]
    [TestCase("::1", false)]
    [TestCase("fd00::1", false)]
    [TestCase("fe80::1", false)]
    [TestCase("::ffff:10.0.0.1", false)]
    [TestCase("8.8.8.8", true)]
    [TestCase("93.184.216.34", true)]
    [TestCase("2606:4700:4700::1111", true)]
    public void IsPublicAddress_classifies_addresses(string ip, bool expected) =>
        NetworkGuard.IsPublicAddress(IPAddress.Parse(ip)).Should().Be(expected);

    [TestCase("http://example.com/feed", true)]
    [TestCase("https://example.com/feed", true)]
    [TestCase("ftp://example.com/feed", false)]
    [TestCase("file:///etc/passwd", false)]
    public void IsAllowedUri_only_allows_http_and_https(string url, bool expected) =>
        NetworkGuard.IsAllowedUri(new Uri(url)).Should().Be(expected);
}

public class SummaryProcessorTests
{
    private static SummaryProcessor Create(SummaryHtmlMode mode, int max = 500, int htmlMax = 2000) =>
        new(Microsoft.Extensions.Options.Options.Create(new FeedsOptions
        {
            SummaryHtml = mode,
            SummaryMaxLength = max,
            SummaryHtmlMaxLength = htmlMax,
        }));

    [Test]
    public void Strip_removes_tags_decodes_entities_and_collapses_whitespace()
    {
        var (text, isHtml) = Create(SummaryHtmlMode.Strip)
            .Process("<p>Hello&nbsp;&amp; <b>welcome</b></p>\n\n<p>to   the   news</p>");

        isHtml.Should().BeFalse();
        text.Should().NotContain("<").And.Contain("welcome").And.Contain("&").And.Contain("to the news");
    }

    [Test]
    public void Strip_drops_script_content()
    {
        var (text, _) = Create(SummaryHtmlMode.Strip).Process("Hi<script>alert('x')</script> there");
        text.Should().NotContain("alert");
    }

    [Test]
    public void Strip_truncates_at_word_boundary()
    {
        var (text, _) = Create(SummaryHtmlMode.Strip, max: 30).Process(string.Join(' ', Enumerable.Repeat("word", 40)));
        text.Length.Should().BeLessThanOrEqualTo(31);
        text.Should().EndWith("…");
    }

    [Test]
    public void Keep_serves_html_but_removes_scripts_handlers_and_javascript_urls()
    {
        var (html, isHtml) = Create(SummaryHtmlMode.Keep).Process(
            "<p onclick=\"evil()\">Hi <a href=\"javascript:alert(1)\">x</a><script>bad()</script><b>bold</b></p>");

        isHtml.Should().BeTrue();
        html.Should().Contain("<b>bold</b>");
        html.Should().NotContainEquivalentOf("script").And.NotContain("onclick").And.NotContain("javascript:");
    }

    [Test]
    public void Keep_truncation_never_leaves_broken_markup()
    {
        var input = "<p>" + string.Concat(Enumerable.Repeat("<b>bold text</b> ", 100)) + "</p>";
        var (html, _) = Create(SummaryHtmlMode.Keep, htmlMax: 101).Process(input);

        html.Count(c => c == '<').Should().Be(html.Count(c => c == '>'));
        System.Text.RegularExpressions.Regex.Matches(html, "<b>").Count
            .Should().Be(System.Text.RegularExpressions.Regex.Matches(html, "</b>").Count);
    }
}

public class FeedFetcherTests
{
    private const string Rss = """
        <?xml version="1.0" encoding="utf-8"?>
        <rss version="2.0" xmlns:media="http://search.yahoo.com/mrss/" xmlns:dc="http://purl.org/dc/elements/1.1/">
          <channel>
            <title>Example News</title>
            <link>http://example.test/</link>
            <item>
              <guid>a1</guid>
              <title>First &amp; best</title>
              <link>/posts/1</link>
              <description>&lt;p&gt;Hello &lt;b&gt;world&lt;/b&gt;&lt;/p&gt;</description>
              <dc:creator>Jane</dc:creator>
              <pubDate>Mon, 01 Jan 2024 10:00:00 GMT</pubDate>
              <media:thumbnail url="http://img.test/1.jpg" />
            </item>
            <item>
              <guid>a2</guid>
              <title>Second</title>
              <link>http://example.test/posts/2</link>
              <description>&lt;img src="/pics/2.png"&gt; text</description>
              <pubDate>Mon, 01 Jan 2024 11:00:00 GMT</pubDate>
            </item>
          </channel>
        </rss>
        """;

    private const string Atom = """
        <?xml version="1.0" encoding="utf-8"?>
        <feed xmlns="http://www.w3.org/2005/Atom">
          <title>Atom Blog</title>
          <link href="http://atom.test/" />
          <entry>
            <id>tag:atom.test,2024:1</id>
            <title>Entry</title>
            <link href="http://atom.test/e1" />
            <updated>2024-01-02T10:00:00Z</updated>
            <summary>Short summary</summary>
            <author><name>Bob</name></author>
          </entry>
        </feed>
        """;

    private class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Ok(string body, string type = "application/xml", string? etag = null)
    {
        var r = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, type),
        };
        if (etag is not null)
        {
            r.Headers.TryAddWithoutValidation("ETag", etag);
        }

        return r;
    }

    private static FeedFetcher Create(StubHandler handler, SummaryHtmlMode mode = SummaryHtmlMode.Strip)
    {
        var options = Microsoft.Extensions.Options.Options.Create(new FeedsOptions { SummaryHtml = mode });
        return new FeedFetcher(new HttpClient(handler), new SummaryProcessor(options), options, TimeProvider.System);
    }

    [Test]
    public async Task Parses_rss_with_images_author_and_relative_links()
    {
        var fetcher = Create(new StubHandler(_ => Ok(Rss, etag: "\"v1\"")));

        var result = await fetcher.FetchAsync("http://example.test/rss", null, null, CancellationToken.None);

        result.NotModified.Should().BeFalse();
        result.ETag.Should().Be("\"v1\"");
        result.Feed!.Title.Should().Be("Example News");
        result.Feed.Items.Should().HaveCount(2);

        var first = result.Feed.Items.Single(i => i.Guid == "a1");
        first.Title.Should().Be("First & best");
        first.Link.Should().Be("http://example.test/posts/1");
        first.Author.Should().Be("Jane");
        first.ImageUrl.Should().Be("http://img.test/1.jpg");
        first.Summary.Should().Be("Hello world");
        first.SummaryIsHtml.Should().BeFalse();

        result.Feed.Items.Single(i => i.Guid == "a2").ImageUrl.Should().Be("http://example.test/pics/2.png");
    }

    [Test]
    public async Task Keep_mode_returns_sanitized_html()
    {
        var fetcher = Create(new StubHandler(_ => Ok(Rss)), SummaryHtmlMode.Keep);

        var result = await fetcher.FetchAsync("http://example.test/rss", null, null, CancellationToken.None);

        var first = result.Feed!.Items.Single(i => i.Guid == "a1");
        first.SummaryIsHtml.Should().BeTrue();
        first.Summary.Should().Contain("<b>world</b>");
    }

    private const string RssWithHtmlImages = """
        <?xml version="1.0" encoding="utf-8"?>
        <rss version="2.0" xmlns:content="http://purl.org/rss/1.0/modules/content/">
          <channel>
            <title>Blog</title>
            <link>http://blog.test/</link>
            <item>
              <guid>full</guid><title>Full text only</title><link>http://blog.test/full</link>
              <description>Plain teaser</description>
              <content:encoded><![CDATA[<p><img src="/tracker.gif" width="1" height="1"><img src="/hero.jpg" width="800"></p>]]></content:encoded>
            </item>
            <item>
              <guid>lazy</guid><title>Lazy loaded</title><link>http://blog.test/lazy</link>
              <description><![CDATA[<img src="data:image/gif;base64,R0lGOD" data-src="/lazy.jpg">]]></description>
            </item>
            <item>
              <guid>set</guid><title>Srcset only</title><link>http://blog.test/set</link>
              <description><![CDATA[<img srcset="/small.jpg 480w, /large.jpg 1200w">]]></description>
            </item>
            <item>
              <guid>none</guid><title>No image</title><link>http://blog.test/none</link>
              <description>Nothing here</description>
            </item>
          </channel>
        </rss>
        """;

    [Test]
    public async Task Finds_images_in_content_encoded_lazy_attributes_and_srcset_but_not_trackers()
    {
        var fetcher = Create(new StubHandler(_ => Ok(RssWithHtmlImages)));

        var result = await fetcher.FetchAsync("http://blog.test/rss", null, null, CancellationToken.None);

        var images = result.Feed!.Items.ToDictionary(i => i.Guid, i => i.ImageUrl);
        images["full"].Should().Be("http://blog.test/hero.jpg");
        images["lazy"].Should().Be("http://blog.test/lazy.jpg");
        images["set"].Should().Be("http://blog.test/small.jpg");
        images["none"].Should().BeNull();
    }

    [TestCase("""<meta property="og:image" content="https://cdn.test/og.jpg">""", "https://cdn.test/og.jpg")]
    [TestCase("""<meta content="/rel.jpg" property="og:image">""", "http://news.test/rel.jpg")]
    [TestCase("""<meta name="twitter:image" content="https://cdn.test/tw.jpg">""", "https://cdn.test/tw.jpg")]
    [TestCase("""<meta name="twitter:image" content="https://cdn.test/tw.jpg"><meta property="og:image" content="https://cdn.test/og.jpg">""", "https://cdn.test/og.jpg")]
    [TestCase("""<meta property="og:image" content="https://cdn.test/a.jpg?x=1&amp;y=2">""", "https://cdn.test/a.jpg?x=1&y=2")]
    [TestCase("""<meta property="og:title" content="Nope">""", null)]
    public async Task Reads_the_preview_image_from_the_article_page(string meta, string? expected)
    {
        var html = $"<html><head>{meta}</head><body></body></html>";
        var fetcher = Create(new StubHandler(_ => Ok(html, "text/html")));

        var image = await fetcher.FindPageImageAsync("http://news.test/story", CancellationToken.None);

        image.Should().Be(expected);
    }

    [Test]
    public async Task A_page_that_cannot_be_read_has_no_preview_image()
    {
        var fetcher = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)));

        (await fetcher.FindPageImageAsync("http://news.test/gone", CancellationToken.None)).Should().BeNull();
    }

    [Test]
    public async Task Parses_atom()
    {
        var fetcher = Create(new StubHandler(_ => Ok(Atom, "application/atom+xml")));

        var result = await fetcher.FetchAsync("http://atom.test/feed", null, null, CancellationToken.None);

        result.Feed!.Title.Should().Be("Atom Blog");
        var item = result.Feed.Items.Single();
        item.Guid.Should().Be("tag:atom.test,2024:1");
        item.Author.Should().Be("Bob");
        item.Summary.Should().Be("Short summary");
    }

    [Test]
    public async Task Sends_conditional_headers_and_handles_304()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.NotModified));
        var fetcher = Create(handler);

        var result = await fetcher.FetchAsync("http://example.test/rss", "\"v1\"", "Mon, 01 Jan 2024 10:00:00 GMT", CancellationToken.None);

        result.NotModified.Should().BeTrue();
        result.Feed.Should().BeNull();
        handler.Requests.Single().Headers.GetValues("If-None-Match").Should().Contain("\"v1\"");
        handler.Requests.Single().Headers.Contains("If-Modified-Since").Should().BeTrue();
    }

    [Test]
    public async Task Malformed_content_is_reported_as_fetch_error()
    {
        var fetcher = Create(new StubHandler(_ => Ok("<html><body>not a feed</body></html>", "text/html")));

        var act = () => fetcher.FetchAsync("http://example.test/", null, null, CancellationToken.None);

        await act.Should().ThrowAsync<FeedFetchException>();
    }

    [Test]
    public async Task Rejects_non_http_urls()
    {
        var fetcher = Create(new StubHandler(_ => Ok(Rss)));

        var act = () => fetcher.FetchAsync("file:///etc/passwd", null, null, CancellationToken.None);

        await act.Should().ThrowAsync<FeedFetchException>();
    }

    [Test]
    public async Task Discovers_feed_from_html_page()
    {
        var handler = new StubHandler(r => r.RequestUri!.AbsolutePath == "/rss.xml"
            ? Ok(Rss)
            : Ok("<html><head><link rel=\"alternate\" type=\"application/rss+xml\" href=\"/rss.xml\"></head></html>", "text/html"));
        var fetcher = Create(handler);

        var found = await fetcher.DiscoverAsync("http://example.test/", CancellationToken.None);

        found.FeedUrl.Should().Be("http://example.test/rss.xml");
        found.Feed.Title.Should().Be("Example News");
    }

    [Test]
    public async Task Http_errors_are_reported_as_fetch_errors()
    {
        var fetcher = Create(new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)));

        var act = () => fetcher.FetchAsync("http://example.test/rss", null, null, CancellationToken.None);

        await act.Should().ThrowAsync<FeedFetchException>().WithMessage("*500*");
    }
}

public class FeedCategorizerTests
{
    private readonly FeedCategorizer _categorizer = new();

    [Test]
    public void Feedly_topics_win_over_keywords() =>
        _categorizer.Categorize(["tech", "news"], "Sports Daily", null, null).Should().Be("Technology");

    [Test]
    public void Keyword_rules_are_the_fallback() =>
        _categorizer.Categorize([], "Linux Weekly", null, "http://lwn.test/rss").Should().Be("Technology");

    [Test]
    public void Unknown_feeds_get_the_default_category() =>
        _categorizer.Categorize([], "Zzz", null, "http://x.test/rss").Should().Be(FeedCategorizer.DefaultCategory);
}
