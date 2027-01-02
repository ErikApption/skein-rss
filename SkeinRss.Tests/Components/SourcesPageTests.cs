using AngleSharp.Dom;
using Bunit;
using SkeinRss.Components.Pages;
using SkeinRss.Reader;

namespace SkeinRss.Tests.Components;

public class SourcesPageTests : ComponentTests
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(5);

    private IRenderedComponent<Sources> Render() => Ctx.Render<Sources>();

    private static IReadOnlyList<IElement> FollowingRows(IRenderedComponent<Sources> cut) =>
        cut.FindAll("section[aria-labelledby=following-title] .source-row");

    private static IReadOnlyList<IElement> ResultRows(IRenderedComponent<Sources> cut) =>
        cut.FindAll("section[aria-labelledby=find-title] .source-row");

    private static void Search(IRenderedComponent<Sources> cut, string text) => Type(cut, "#search", text);

    private static IElement AddressButton(IRenderedComponent<Sources> cut) => cut.FindAll(".row-form")[0].QuerySelector("button")!;

    private static string Status(IRenderedComponent<Sources> cut) => cut.Find("[role=alert]").TextContent.Trim();

    // ---- Following list ----

    [Test]
    public void Lists_what_is_followed_with_icon_name_category_and_address()
    {
        Reader.Following.Add(Make.Source(1, "Ars Technica", "Tech", auto: true));
        Reader.Following.Add(Make.Source(2, "BBC News", "My News", auto: false, icon: null));

        var cut = Render();

        var rows = FollowingRows(cut);
        rows.Should().HaveCount(2);
        rows[0].QuerySelector("img.source-icon")!.GetAttribute("src").Should().Be("https://icons.test/s.png");
        rows[0].QuerySelector(".title")!.TextContent.Should().Be("Ars Technica");
        rows[0].QuerySelector(".meta")!.TextContent.Should().Be("Tech (auto) / https://ars-technica.test/rss");
        rows[1].QuerySelector(".source-icon.placeholder").Should().NotBeNull();
        rows[1].QuerySelector(".meta")!.TextContent.Should().StartWith("My News / ", "a category chosen by the user is not marked auto");
    }

    [Test]
    public void Says_so_when_nothing_is_followed()
    {
        var cut = Render();

        cut.Find("section[aria-labelledby=following-title] .empty").TextContent.Should().Be("You are not following anything yet.");
    }

    // ---- Searching ----

    [Test]
    public void Asks_for_at_least_two_letters_before_searching()
    {
        var cut = Render();
        cut.Find("section[aria-labelledby=find-title] .empty").TextContent.Should().Contain("at least two letters");

        Search(cut, "a");

        Reader.Searches.Should().BeEmpty();
        cut.Find("section[aria-labelledby=find-title] .empty").TextContent.Should().Contain("at least two letters");
    }

    [Test]
    public void Search_results_show_icon_description_topics_and_followers()
    {
        Reader.SearchResults =
        [
            Make.Hit("Space News", "https://space.test/rss", "All about space", ["space", "science", "tech", "news", "extra"], 12345),
        ];
        var cut = Render();

        Search(cut, "space");

        cut.WaitForAssertion(() => ResultRows(cut).Should().ContainSingle(), Debounce);
        var row = ResultRows(cut)[0];
        row.QuerySelector("img.source-icon")!.GetAttribute("src").Should().Be("https://icons.test/hit.png");
        row.QuerySelector(".title")!.TextContent.Should().Be("Space News");
        row.QuerySelector(".desc")!.TextContent.Should().Be("All about space");
        row.QuerySelectorAll(".topics .inline-flex, .topics > div").Length.Should().BeGreaterThan(0);
        row.TextContent.Should().Contain("space").And.Contain("science").And.Contain("tech").And.Contain("news");
        row.TextContent.Should().NotContain("extra", "only the first four topics are shown");
        row.QuerySelector(".meta")!.TextContent.Should().Be("12,345 followers");
        Reader.Searches.Should().Equal("space");
    }

    [Test]
    public void Typing_quickly_searches_once_for_the_final_text()
    {
        Reader.SearchResults = [Make.Hit("Space News", "https://space.test/rss")];
        var cut = Render();

        Search(cut, "sp");
        Search(cut, "spa");
        Search(cut, "space");

        cut.WaitForAssertion(() => ResultRows(cut).Should().ContainSingle(), Debounce);
        Reader.Searches.Should().Equal("space");
    }

    [Test]
    public void A_search_with_no_results_says_so()
    {
        var cut = Render();

        Search(cut, "zzzz");

        cut.WaitForAssertion(
            () => cut.Find("section[aria-labelledby=find-title] .empty").TextContent.Should().Be("No feeds found."), Debounce);
    }

    [Test]
    public void When_search_is_down_the_page_points_to_following_by_address()
    {
        Reader.SearchError = new ReaderException("The feed search is not available right now.");
        var cut = Render();

        Search(cut, "space");

        cut.WaitForAssertion(
            () => cut.Find("section[aria-labelledby=find-title] .empty").TextContent.Should().Contain("follow a feed by its address"), Debounce);
    }

    [Test]
    public void Clearing_the_search_clears_the_results()
    {
        Reader.SearchResults = [Make.Hit("Space News", "https://space.test/rss")];
        var cut = Render();
        Search(cut, "space");
        cut.WaitForAssertion(() => ResultRows(cut).Should().ContainSingle(), Debounce);

        Search(cut, "");
        ResultRows(cut).Should().BeEmpty();
        cut.Find("section[aria-labelledby=find-title] .empty").TextContent.Should().Contain("at least two letters");
    }

    [Test]
    public void Leaving_the_page_after_clearing_the_search_does_not_fail()
    {
        // Clearing the box cancels the pending search. Leaving the page then must not touch that search again.
        var cut = Render();
        Search(cut, "space");
        Search(cut, "");

        // The renderer calls Dispose when the page is left. Call it directly so a failure surfaces here.
        var leave = () => cut.Instance.Dispose();

        leave.Should().NotThrow();
    }

    [Test]
    public void Leaving_the_page_while_a_search_is_waiting_does_not_fail()
    {
        var cut = Render();
        Search(cut, "space");

        // The renderer calls Dispose when the page is left. Call it directly so a failure surfaces here.
        var leave = () => cut.Instance.Dispose();

        leave.Should().NotThrow();
        Reader.Searches.Should().BeEmpty("the waiting search was cancelled");
    }

    // ---- Following from a result ----

    [Test]
    public void Following_a_result_adds_it_to_the_list_and_says_where_it_went()
    {
        Reader.SearchResults = [Make.Hit("Space News", "https://space.test/rss", topics: ["space", "science"])];
        var cut = Render();
        Search(cut, "space");
        cut.WaitForAssertion(() => ResultRows(cut).Should().ContainSingle(), Debounce);

        cut.Find("section[aria-labelledby=find-title] .source-row button").Click();

        // The search that produced the result may still be finishing on the renderer, so the follow can land a moment later.
        cut.WaitForAssertion(() => Status(cut).Should().Be("Following space.test in News."), Debounce);
        var followed = Reader.Followed.Should().ContainSingle().Subject;
        followed.Url.Should().Be("https://space.test/rss");
        followed.Topics.Should().Equal("space", "science");
        FollowingRows(cut).Should().ContainSingle();
    }

    [Test]
    public void A_result_that_is_already_followed_cannot_be_followed_again()
    {
        Reader.Following.Add(Make.Source(1, "Space News") with { FeedUrl = "https://space.test/rss" });
        Reader.SearchResults = [Make.Hit("Space News", "https://space.test/rss")];
        var cut = Render();

        Search(cut, "space");
        cut.WaitForAssertion(() => ResultRows(cut).Should().ContainSingle(), Debounce);

        var button = ResultRows(cut)[0].QuerySelector("button")!;
        button.TextContent.Trim().Should().Be("Following");
        button.HasAttribute("disabled").Should().BeTrue();
    }

    // ---- Following by address ----

    [Test]
    public void An_empty_address_asks_for_one()
    {
        var cut = Render();

        AddressButton(cut).Click();

        Status(cut).Should().Be("Enter the address of a feed or of a site that has one.");
        Reader.Followed.Should().BeEmpty();
    }

    [Test]
    public void An_address_without_a_scheme_is_followed_over_https_and_the_box_is_cleared()
    {
        var cut = Render();
        Type(cut, "#address", "example.com/feed.xml");

        AddressButton(cut).Click();

        Reader.Followed.Should().ContainSingle().Which.Url.Should().Be("https://example.com/feed.xml");
        Status(cut).Should().Be("Following example.com in News.");
        cut.Find("#address").GetAttribute("value").Should().BeNullOrEmpty();
    }

    [Test]
    public void An_address_with_a_scheme_is_used_as_typed()
    {
        var cut = Render();
        Type(cut, "#address", "http://example.com/rss");

        AddressButton(cut).Click();

        Reader.Followed.Single().Url.Should().Be("http://example.com/rss");
    }

    [Test]
    public void A_failed_follow_shows_the_reason_and_keeps_the_address()
    {
        Reader.FollowError = new ReaderException("No RSS or Atom feed was found at this address.");
        var cut = Render();
        Type(cut, "#address", "example.com");

        AddressButton(cut).Click();

        Status(cut).Should().Be("No RSS or Atom feed was found at this address.");
        cut.Find("[role=alert]").ClassList.Should().Contain(c => c.Contains("alert-danger"), "a failure is styled as an error");
        cut.Find("#address").GetAttribute("value").Should().Be("example.com");
        FollowingRows(cut).Should().BeEmpty();
    }

    // ---- Managing ----

    [Test]
    public void Selecting_a_followed_source_opens_its_controls()
    {
        Reader.Following.Add(Make.Source(1, "Ars Technica", "Tech"));
        var cut = Render();
        cut.Find("section[aria-labelledby=following-title] .manage").TextContent.Should().Contain("Select a followed source");

        FollowingRows(cut)[0].Click();

        FollowingRows(cut)[0].ClassList.Should().Contain("selected");
        var manage = cut.Find(".manage").TextContent;
        manage.Should().Contain("Ars Technica").And.Contain("(Tech)");
        cut.Find("button:contains('Unfollow')").Should().NotBeNull();
    }

    [Test]
    public void A_followed_source_can_be_selected_from_the_keyboard()
    {
        Reader.Following.Add(Make.Source(1, "Ars Technica"));
        var cut = Render();

        FollowingRows(cut)[0].KeyDown(new Microsoft.AspNetCore.Components.Web.KeyboardEventArgs { Key = "Enter" });

        FollowingRows(cut)[0].ClassList.Should().Contain("selected");
    }

    [Test]
    public void Moving_to_a_category_updates_the_source()
    {
        Reader.Following.Add(Make.Source(1, "Ars Technica", "Tech"));
        var cut = Render();
        FollowingRows(cut)[0].Click();

        Type(cut, "input[aria-label='Category name']", "Work");
        cut.Find("button:contains('Move')").Click();

        Status(cut).Should().Be("Ars Technica is now in Work.");
        cut.Find(".manage").TextContent.Should().Contain("(Work)");
        FollowingRows(cut)[0].QuerySelector(".meta")!.TextContent.Should().StartWith("Work / ", "a chosen category is no longer auto");
        cut.Find("input[aria-label='Category name']").GetAttribute("value").Should().BeNullOrEmpty();
    }

    [Test]
    public void Moving_without_a_category_name_explains_what_is_missing()
    {
        Reader.Following.Add(Make.Source(1, "Ars Technica"));
        var cut = Render();
        FollowingRows(cut)[0].Click();

        cut.Find("button:contains('Move')").Click();

        Status(cut).Should().Be("Select a followed source and enter a category name.");
    }

    [Test]
    public void Unfollowing_removes_the_source_and_clears_the_selection()
    {
        Reader.Following.Add(Make.Source(1, "Ars Technica"));
        Reader.Following.Add(Make.Source(2, "BBC News"));
        var cut = Render();
        FollowingRows(cut)[0].Click();

        cut.Find("button:contains('Unfollow')").Click();

        Reader.Unfollowed.Should().Equal(1);
        Status(cut).Should().Be("Unfollowed Ars Technica.");
        FollowingRows(cut).Select(r => r.QuerySelector(".title")!.TextContent).Should().Equal("BBC News");
        cut.FindAll("button:contains('Unfollow')").Should().BeEmpty();
        cut.Find(".manage").TextContent.Should().Contain("Select a followed source");
    }

    // ---- Preview ----

    private static IElement PreviewButton(IRenderedComponent<Sources> cut) =>
        ResultRows(cut)[0].QuerySelectorAll("button").Single(b => b.TextContent.Contains("preview", StringComparison.OrdinalIgnoreCase));

    private IRenderedComponent<Sources> RenderWithResult(SearchHit hit)
    {
        Reader.SearchResults = [hit];
        var cut = Render();
        Search(cut, "space");
        cut.WaitForAssertion(() => ResultRows(cut).Should().ContainSingle(), Debounce);
        return cut;
    }

    [Test]
    public void Every_result_has_a_preview_button_next_to_follow()
    {
        var cut = RenderWithResult(Make.Hit("Space News", "https://space.test/rss"));

        var buttons = ResultRows(cut)[0].QuerySelectorAll("button").Select(b => b.TextContent.Trim()).ToList();
        buttons.Should().Equal("Follow", "Preview");
        cut.FindAll(".feed-preview").Should().BeEmpty("nothing is fetched until the user asks");
        Reader.Previews.Should().BeEmpty();
    }

    [Test]
    public void Preview_shows_the_feed_address_and_its_headlines()
    {
        Reader.PreviewResult = new FeedPreview(
            "https://space.test/feed.xml", "Space News", "https://space.test",
            [new PreviewItem("Launch today", new Uri("https://space.test/1"), "1h"), new PreviewItem("Moon base", null, "2d")]);
        var cut = RenderWithResult(Make.Hit("Space News", "https://space.test/rss"));

        PreviewButton(cut).Click();

        cut.WaitForAssertion(() => cut.Find(".feed-preview .preview-source code").TextContent.Should().Be("https://space.test/feed.xml"), Debounce);
        var items = cut.FindAll(".feed-preview .preview-items li");
        items.Select(i => i.QuerySelector("a, span")!.TextContent).Should().Equal("Launch today", "Moon base");
        items[0].QuerySelector("a")!.GetAttribute("href").Should().Be("https://space.test/1");
        items[0].QuerySelector("a")!.GetAttribute("rel").Should().Contain("noopener");
        items[0].QuerySelector(".meta")!.TextContent.Should().Be("1h");
        items[1].QuerySelector("a").Should().BeNull("an item without a link is plain text");
        Reader.Previews.Should().Equal("https://space.test/rss");
        ResultRows(cut).Should().ContainSingle("the preview is part of its result row, not another result");
    }

    [Test]
    public void Preview_can_be_hidden_again()
    {
        var cut = RenderWithResult(Make.Hit("Space News", "https://space.test/rss"));
        PreviewButton(cut).Click();
        cut.WaitForAssertion(() => cut.FindAll(".feed-preview").Should().ContainSingle(), Debounce);
        PreviewButton(cut).TextContent.Trim().Should().Be("Hide preview");

        PreviewButton(cut).Click();

        cut.FindAll(".feed-preview").Should().BeEmpty();
        PreviewButton(cut).TextContent.Trim().Should().Be("Preview");
    }

    [Test]
    public void Preview_of_a_feed_without_items_says_so()
    {
        var cut = RenderWithResult(Make.Hit("Space News", "https://space.test/rss"));

        PreviewButton(cut).Click();

        cut.WaitForAssertion(() => cut.Find(".feed-preview").TextContent.Should().Contain("This feed has no items yet."), Debounce);
    }

    [Test]
    public void A_preview_that_fails_shows_the_reason_in_place()
    {
        Reader.PreviewError = new ReaderException("The request timed out.");
        var cut = RenderWithResult(Make.Hit("Space News", "https://space.test/rss"));

        PreviewButton(cut).Click();

        cut.WaitForAssertion(() => cut.Find(".feed-preview").TextContent.Trim().Should().Be("The request timed out."), Debounce);
        cut.FindAll("[role=alert]").Should().BeEmpty("the page status line is for follow and unfollow");
    }

    [Test]
    public void A_new_search_closes_the_preview()
    {
        var cut = RenderWithResult(Make.Hit("Space News", "https://space.test/rss"));
        PreviewButton(cut).Click();
        cut.WaitForAssertion(() => cut.FindAll(".feed-preview").Should().ContainSingle(), Debounce);

        Search(cut, "spac");

        cut.FindAll(".feed-preview").Should().BeEmpty();
    }

    [Test]
    public void A_result_can_be_followed_from_its_open_preview()
    {
        var cut = RenderWithResult(Make.Hit("Space News", "https://space.test/rss"));
        PreviewButton(cut).Click();
        cut.WaitForAssertion(() => cut.FindAll(".feed-preview").Should().ContainSingle(), Debounce);

        ResultRows(cut)[0].QuerySelector("button")!.Click();

        cut.WaitForAssertion(() => Reader.Followed.Should().ContainSingle(), Debounce);
    }

    // ---- RSSHub ----

    [Test]
    public void An_RSSHub_result_has_the_RSSHub_icon_and_badge()
    {
        var hit = new SearchHit(
            "https://rsshub.app/github/activity/DIYgod", "GitHub - User Activities", "Generated by RSSHub for https://github.com/DIYgod",
            "https://github.com/DIYgod", SearchHit.RssHubIconUrl, [], 0, IsRssHub: true);
        var cut = RenderWithResult(hit);

        var row = ResultRows(cut)[0];

        row.QuerySelector("img.source-icon")!.GetAttribute("src").Should().Be("icons/rsshub.svg");
        row.QuerySelector(".topics")!.TextContent.Should().Contain("RSSHub");
        row.QuerySelector(".title")!.TextContent.Should().Be("GitHub - User Activities");
    }

    [Test]
    public void A_regular_result_has_no_RSSHub_badge()
    {
        var cut = RenderWithResult(Make.Hit("Space News", "https://space.test/rss", topics: ["space"]));

        ResultRows(cut)[0].QuerySelector(".topics")!.TextContent.Should().NotContain("RSSHub");
    }
}