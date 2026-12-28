using Bunit;
using SkeinRss.Components.Pages;
using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Reader;

namespace SkeinRss.Tests.Components;

public class StoriesPageTests : ComponentTests
{
    private IRenderedComponent<Stories> Render(string path = "/")
    {
        Nav.NavigateTo(path);
        return Ctx.Render<Stories>();
    }

    /// <summary>What the browser does when the end of the list comes near the screen.</summary>
    private static void LoadMore(IRenderedComponent<Stories> cut) => cut.InvokeAsync(cut.Instance.OnNearEnd).Wait();

    private static string[] Titles(IRenderedComponent<Stories> cut) =>
        cut.FindAll(".tile-title").Select(t => t.TextContent.Trim()).ToArray();

    // ---- Which stories are asked for ----

    [TestCase("/", SelectionKind.Today, "Today")]
    [TestCase("/all", SelectionKind.All, "All")]
    [TestCase("/read-later", SelectionKind.ReadLater, "Read later")]
    [TestCase("/recent", SelectionKind.Recent, "Recently read")]
    public void Each_page_asks_for_its_own_list_and_titles_itself(string path, SelectionKind kind, string title)
    {
        var cut = Render(path);

        Reader.TileRequests.Should().ContainSingle().Which.Selection.Kind.Should().Be(kind);
        cut.Find("h1").TextContent.Should().Be(title);
    }

    [Test]
    public void A_category_page_is_titled_with_the_category_name()
    {
        Reader.Sidebar = [Make.Category(20, "Tech"), Make.FeedItem(2, "Ars Technica")];

        var cut = Render("/category/20");

        cut.Find("h1").TextContent.Should().Be("Tech");
        Reader.TileRequests.Single().Selection.Should().Be(new Selection(SelectionKind.Category, 20, "Tech"));
    }

    [Test]
    public void A_feed_page_is_titled_with_the_feed_name()
    {
        Reader.Sidebar = [Make.Category(20, "Tech"), Make.FeedItem(2, "Ars Technica")];

        var cut = Render("/feed/2");

        cut.Find("h1").TextContent.Should().Be("Ars Technica");
        Reader.TileRequests.Single().Selection.Should().Be(new Selection(SelectionKind.Feed, 2, "Ars Technica"));
    }

    [Test]
    public void An_unknown_feed_still_loads_with_a_generic_title()
    {
        var cut = Render("/feed/99");

        cut.Find("h1").TextContent.Should().Be("Feed");
    }

    // ---- Stories ----

    [Test]
    public void Stories_are_shown_as_cards_with_one_date_header_per_day()
    {
        Reader.TileSource = (_, _) =>
        [
            Make.Tile(1, "First", header: true, dateHeader: "Dec 23, 2026"),
            Make.Tile(2, "Second"),
            Make.Tile(3, "Third", header: true, dateHeader: "Dec 22, 2026"),
        ];

        var cut = Render();

        cut.FindAll("h2.date-header").Select(h => h.TextContent).Should().Equal("Dec 23, 2026", "Dec 22, 2026");
        Titles(cut).Should().Equal("First", "Second", "Third");
    }

    [Test]
    public void A_clustered_story_is_one_card_with_its_other_sources()
    {
        Reader.TileSource = (_, _) =>
        [
            Make.Tile(1, "Rust ships", others:
            [
                Make.Other(2, "BBC News", "Rust 1.99 released"),
                Make.Other(3, "The Guardian", "New Rust lands"),
            ]),
        ];

        var cut = Render();

        cut.FindAll(".tile").Should().ContainSingle();
        cut.FindAll(".cluster li").Should().HaveCount(2);
    }

    [Test]
    public void While_loading_placeholders_are_shown()
    {
        Reader.Gate = new TaskCompletionSource();
        Reader.TileSource = (_, _) => [Make.Tile(1, "Loaded")];

        var cut = Render();

        cut.FindAll(".tile").Should().BeEmpty();
        cut.FindAll(".skeleton-row").Should().NotBeEmpty();

        Reader.Gate.SetResult();
        cut.WaitForAssertion(() => Titles(cut).Should().Equal("Loaded"));
        cut.FindAll(".skeleton-row").Should().BeEmpty();
    }

    [TestCase("/", "Nothing here yet. Follow some sources to fill this page.")]
    [TestCase("/read-later", "Nothing saved yet.")]
    [TestCase("/recent", "Stories you open show up here.")]
    public void An_empty_list_says_what_to_do(string path, string text)
    {
        var cut = Render(path);

        cut.Find(".empty").TextContent.Should().Contain(text);
    }

    [Test]
    public void Today_says_it_covers_a_day_and_points_to_all_for_older_stories()
    {
        Reader.TileSource = (_, _) => [Make.Tile()];

        var cut = Render("/");

        var note = cut.Find(".window-note");
        note.TextContent.Should().Contain("last 24 hours");
        note.QuerySelector("a")!.GetAttribute("href").Should().Be("all");
    }

    [Test]
    public void The_note_waits_until_the_whole_list_is_shown_and_only_appears_on_today()
    {
        Reader.TileSource = (_, _) => [.. Enumerable.Range(1, 60).Select(i => Make.Tile(i, $"Story {i}"))];

        var today = Render("/");
        today.FindAll(".window-note").Should().BeEmpty("there are more stories below");
        LoadMore(today);
        today.FindAll(".window-note").Should().ContainSingle();

        Nav.NavigateTo("/all");
        today.WaitForAssertion(() => today.Find("h1").TextContent.Should().Be("All"));
        today.FindAll(".window-note").Should().BeEmpty();
    }

    [Test]
    public void A_notice_about_failed_feeds_is_shown()
    {
        Reader.Notice = "BBC News: HTTP 500";
        Reader.TileSource = (_, _) => [Make.Tile()];

        var cut = Render();

        cut.Find(".notice").TextContent.Should().Be("BBC News: HTTP 500");
    }

    // ---- Failures ----

    [Test]
    public void A_failed_load_shows_the_reason_and_can_be_retried()
    {
        Reader.TilesError = new ReaderException("The server could not be reached.");
        var cut = Render();

        cut.Find("[role=alert]").TextContent.Should().Contain("The stories could not be loaded").And.Contain("The server could not be reached.");

        Reader.TilesError = null;
        Reader.TileSource = (_, _) => [Make.Tile(1, "Back again")];
        cut.Find("[role=alert] button").Click();

        cut.WaitForAssertion(() => Titles(cut).Should().Equal("Back again"));
        cut.FindAll("[role=alert]").Should().BeEmpty();
        Reader.Invalidations.Should().Be(1, "retrying asks the server again");
    }

    [Test]
    public void An_unexpected_network_failure_gets_a_friendly_message()
    {
        Reader.TilesError = new HttpRequestException("socket closed");

        var cut = Render();

        cut.Find("[role=alert]").TextContent.Should().Contain("could not be reached").And.NotContain("socket closed");
    }

    // ---- Search ----

    [Test]
    public void Typing_in_the_search_box_filters_on_the_server_side_list()
    {
        Reader.TileSource = (_, query) => query == "rust" ? [Make.Tile(1, "Rust ships")] : [Make.Tile(1, "Rust ships"), Make.Tile(2, "Other news")];
        var cut = Render();
        Titles(cut).Should().HaveCount(2);

        Type(cut, "input[type=search]", "rust");

        cut.WaitForAssertion(() => Titles(cut).Should().Equal("Rust ships"));
        Reader.TileRequests.Last().Query.Should().Be("rust");
    }

    [Test]
    public void A_search_with_no_matches_says_so()
    {
        Reader.TileSource = (_, query) => query.Length > 0 ? [] : [Make.Tile()];
        var cut = Render();

        Type(cut, "input[type=search]", "nothing like this");

        cut.WaitForAssertion(() => cut.Find(".empty").TextContent.Should().Be("No stories match your search."));
    }

    // ---- Paging ----

    [Test]
    public void Long_lists_show_fifty_at_a_time_and_load_more_near_the_end()
    {
        Reader.TileSource = (_, _) => [.. Enumerable.Range(1, 120).Select(i => Make.Tile(i, $"Story {i}"))];
        var cut = Render();

        cut.FindAll(".tile").Should().HaveCount(50);

        LoadMore(cut);
        cut.FindAll(".tile").Should().HaveCount(100);

        LoadMore(cut);
        cut.FindAll(".tile").Should().HaveCount(120);
        cut.FindAll(".load-more").Should().BeEmpty("everything is showing");
    }

    [Test]
    public void The_page_watches_the_end_of_the_list_while_stories_are_left()
    {
        Reader.TileSource = (_, _) => [.. Enumerable.Range(1, 60).Select(i => Make.Tile(i, $"Story {i}"))];
        var cut = Render();
        cut.WaitForElement(".load-more");

        cut.WaitForAssertion(() => Ctx.JSInterop.Invocations["skein.watchEnd"].Should().NotBeEmpty());
        LoadMore(cut);
        LoadMore(cut);

        cut.FindAll(".tile").Should().HaveCount(60, "asking again after the end changes nothing");
        cut.FindAll(".load-more").Should().BeEmpty();
    }
    // ---- Read state ----

    [Test]
    public void Opening_a_story_marks_it_read_and_dims_it()
    {
        var tile = Make.Tile(1, "Rust ships");
        Reader.TileSource = (_, _) => [tile];
        var cut = Render();

        cut.Find(".tile-title a").Click();

        Reader.MarkedRead.Should().ContainSingle().Which.Id.Should().Be(1);
        cut.Find(".tile").ClassList.Should().Contain("read");
    }

    [Test]
    public void Saving_a_story_marks_it_saved()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "Rust ships")];
        var cut = Render();

        cut.Find(".tile-actions button").Click();

        Reader.Toggled.Should().ContainSingle();
        cut.Find(".tile-actions button").TextContent.Trim().Should().Be("Saved");
    }

    [Test]
    public void Removing_a_story_from_the_read_later_list_takes_it_off_the_page()
    {
        Reader.SaveResult = false;
        Reader.TileSource = (_, _) => [Make.Tile(1, "Keep", isSaved: true), Make.Tile(2, "Drop", isSaved: true)];
        var cut = Render("/read-later");

        cut.FindAll(".tile")[1].QuerySelector(".tile-actions button")!.Click();

        Titles(cut).Should().Equal("Keep");
    }

    [Test]
    public void Mark_all_read_covers_the_current_list_and_reloads()
    {
        Reader.TileSource = (_, _) => [Make.Tile()];
        var cut = Render();
        var requests = Reader.TileRequests.Count;

        cut.Find("button[aria-label='Mark all as read']").Click();

        Reader.MarkAllCalls.Should().ContainSingle().Which.Should().Be((Selection.Today, ""));
        Reader.TileRequests.Count.Should().BeGreaterThan(requests);
    }

    [Test]
    public void Mark_all_read_respects_the_search()
    {
        Reader.TileSource = (_, _) => [Make.Tile()];
        var cut = Render();
        Type(cut, "input[type=search]", "rust");

        cut.Find("button[aria-label='Mark all as read']").Click();

        Reader.MarkAllCalls.Single().Query.Should().Be("rust");
    }

    [Test]
    public void Refresh_drops_the_cache_and_reloads()
    {
        Reader.TileSource = (_, _) => [Make.Tile()];
        var cut = Render();

        cut.Find("button[aria-label='Refresh']").Click();

        Reader.Invalidations.Should().Be(1);
        Reader.TileRequests.Should().HaveCount(2);
    }

    // ---- Navigating between lists ----

    [Test]
    public void The_same_page_follows_the_address_to_another_list()
    {
        Reader.Sidebar = [Make.Category(20, "Tech"), Make.FeedItem(2, "Ars Technica")];
        Reader.TileSource = (selection, _) => [Make.Tile(1, $"Story of {selection.Title}")];
        var cut = Render("/");
        Titles(cut).Should().Equal("Story of Today");

        Nav.NavigateTo("/category/20");
        cut.WaitForAssertion(() =>
        {
            cut.Find("h1").TextContent.Should().Be("Tech");
            Titles(cut).Should().Equal("Story of Tech");
        });

        Nav.NavigateTo("/feed/2");
        cut.WaitForAssertion(() => cut.Find("h1").TextContent.Should().Be("Ars Technica"));

        Nav.NavigateTo("/recent");
        cut.WaitForAssertion(() => cut.Find("h1").TextContent.Should().Be("Recently read"));
    }

    [Test]
    public void Going_to_a_different_page_does_not_reload_the_list()
    {
        Reader.TileSource = (_, _) => [Make.Tile()];
        var cut = Render();
        var requests = Reader.TileRequests.Count;

        Nav.NavigateTo("/sources");

        Reader.TileRequests.Should().HaveCount(requests);
        cut.Find("h1").TextContent.Should().Be("Today");
    }

    [Test]
    public void A_new_list_starts_with_an_empty_search_and_the_first_page()
    {
        Reader.TileSource = (_, _) => [.. Enumerable.Range(1, 80).Select(i => Make.Tile(i, $"Story {i}"))];
        var cut = Render("/");
        Type(cut, "input[type=search]", "rust");
        LoadMore(cut);

        Nav.NavigateTo("/all");

        cut.WaitForAssertion(() =>
        {
            cut.Find("input[type=search]").GetAttribute("value").Should().BeNullOrEmpty();
            cut.FindAll(".tile").Should().HaveCount(50);
        });
        Reader.TileRequests.Last().Query.Should().BeEmpty();
    }
    [Test]
    public void The_view_button_switches_between_list_and_tiles()
    {
        Reader.TileSource = (_, _) => [Make.Tile()];
        var cut = Render();
        cut.WaitForElement(".stories").ClassList.Should().NotContain("grid");
        cut.Find("button[aria-label='Tile view']").Click();
        cut.Find(".stories").ClassList.Should().Contain("grid");
        cut.Find("button[aria-label='List view']").Click();
        cut.Find(".stories").ClassList.Should().NotContain("grid");
    }

    [Test]
    public void The_diagnostics_download_is_hidden_by_default()
    {
        var cut = Render();
        cut.FindAll("a[href='diagnostics/items.json']").Should().BeEmpty();
    }

    [Test]
    public void The_diagnostics_download_shows_when_enabled()
    {
        Ctx.Services.Configure<SkeinRss.Options.DiagnosticsOptions>(o => o.Enabled = true);
        var link = Render().Find("a[href='diagnostics/items.json']");
        link.HasAttribute("download").Should().BeTrue();
    }

    [Test]
    public void New_items_on_the_server_show_up_without_a_reload()
    {
        var stories = new List<StoryTile> { Make.Tile(1, "Old story") };
        Reader.TileSource = (_, _) => [.. stories];
        var cut = Render();
        cut.WaitForAssertion(() => Titles(cut).Should().Equal("Old story"));

        stories.Insert(0, Make.Tile(2, "New story"));
        Reader.RaiseStoriesChanged();

        cut.WaitForAssertion(() => Titles(cut).Should().Equal("New story", "Old story"));
    }

    [Test]
    public void A_live_update_keeps_the_search_and_the_stories_shown()
    {
        Reader.TileSource = (_, q) => [.. Enumerable.Range(1, 60).Select(i => Make.Tile(i, $"Story {i}"))];
        var cut = Render();
        Type(cut, "input[type=search]", "Story");
        cut.WaitForElement(".load-more");
        LoadMore(cut);
        Reader.RaiseStoriesChanged();
        cut.WaitForAssertion(() => Reader.TileRequests.Last().Query.Should().Be("Story"));
        cut.WaitForAssertion(() => Titles(cut).Should().HaveCount(60));
    }

    [Test]
    public void Saved_lists_do_not_reload_on_server_updates()
    {
        Reader.TileSource = (_, _) => [Make.Tile()];
        var cut = Render("/read-later");
        cut.WaitForElement(".tile");
        var before = Reader.TileRequests.Count;
        Reader.RaiseStoriesChanged();
        Reader.TileRequests.Should().HaveCount(before);
    }

    [Test]
    public void Mark_as_read_dims_the_story_without_opening_it()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "First"), Make.Tile(2, "Second")];
        var cut = Render();
        cut.WaitForElement(".tile");
        cut.FindAll(".tile")[1].QuerySelector("button.mark-read")!.Click();

        cut.WaitForAssertion(() => cut.FindAll(".tile")[1].ClassList.Should().Contain("read"));
        cut.FindAll(".tile")[0].ClassList.Should().NotContain("read");
        Reader.MarkedReadUnopened.Should().ContainSingle().Which.Id.Should().Be(2);
        Reader.MarkedRead.Should().BeEmpty();
        cut.FindAll(".tile")[1].QuerySelector("button.mark-read").Should().BeNull();
    }

    [Test]
    public void The_page_starts_watching_the_stories_and_reports_the_ones_seen_for_30_seconds()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "One")];
        var cut = Render();
        cut.WaitForElement(".tile");

        cut.WaitForAssertion(() => Ctx.JSInterop.Invocations["skein.trackSeen"].Should().NotBeEmpty());
        _ = cut.InvokeAsync(() => cut.Instance.OnSeen(1));
        cut.WaitForAssertion(() => Reader.Seen.Should().Equal(1));
    }

    [Test]
    public void The_ages_of_the_stories_move_on_every_minute()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "One")];
        var cut = Render();
        cut.WaitForElement(".tile");
        cut.Find(".tile-source span").TextContent.Should().Contain("/ 1h");

        _ = cut.InvokeAsync(() => Time.Advance(TimeSpan.FromHours(1)));

        cut.WaitForAssertion(() => cut.Find(".tile-source span").TextContent.Should().Contain("/ 2h"));
        Reader.TileRequests.Should().ContainSingle("the ages change in place, without loading the stories again");
    }

    [Test]
    public void Mark_all_read_offers_an_undo_for_30_seconds()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "One")];
        Reader.MarkAllResult = [1, 5];
        var cut = Render();
        cut.WaitForElement(".tile");

        cut.Find("button[aria-label='Mark all as read']").Click();
        cut.WaitForElement(".undo-bar");

        _ = cut.InvokeAsync(() => Time.Advance(TimeSpan.FromSeconds(30)));
        cut.WaitForAssertion(() => cut.FindAll(".undo-bar").Should().BeEmpty());
        Reader.Undone.Should().BeEmpty();
    }

    [Test]
    public void Undo_gives_back_what_mark_all_read_marked_and_reloads()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "One")];
        Reader.MarkAllResult = [1, 5];
        var cut = Render();
        cut.WaitForElement(".tile");
        cut.Find("button[aria-label='Mark all as read']").Click();

        cut.WaitForElement(".undo-bar button.undo").Click();

        cut.WaitForAssertion(() => Reader.Undone.Should().ContainSingle().Which.Should().Equal(1, 5));
        cut.FindAll(".undo-bar").Should().BeEmpty();
        Reader.TileRequests.Should().HaveCount(3, "the list loads, reloads after marking, and reloads after the undo");
    }

    [Test]
    public void No_undo_is_offered_when_nothing_was_marked()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "One", isRead: true)];
        Reader.MarkAllResult = [];
        var cut = Render();
        cut.WaitForElement(".tile");

        cut.Find("button[aria-label='Mark all as read']").Click();

        cut.WaitForAssertion(() => Reader.MarkAllCalls.Should().ContainSingle());
        cut.FindAll(".undo-bar").Should().BeEmpty();
    }

    [Test]
    public void Not_interested_moves_the_story_into_the_collapsed_section_of_its_day()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "One"), Make.Tile(2, "Two")];
        var cut = Render();
        cut.WaitForElement(".tile");

        cut.FindAll(".tile")[0].QuerySelector("button.not-interested")!.Click();

        cut.WaitForAssertion(() => cut.FindAll(".not-interested-group .tile").Should().ContainSingle());
        Reader.NotInterested.Should().ContainSingle().Which.Id.Should().Be(1);
        var group = cut.Find("details.not-interested-group");
        group.HasAttribute("open").Should().BeFalse("the section starts collapsed");
        group.QuerySelector("summary")!.TextContent.Should().Be("Not interested (1)");
        Titles(cut).Should().Equal("Two", "One");
    }

    [Test]
    public void Each_day_keeps_its_own_not_interested_section_at_its_bottom()
    {
        Reader.TileSource = (_, _) =>
        [
            Make.Tile(1, "Dec 23 skipped", header: true, notInterested: true),
            Make.Tile(2, "Dec 23 kept"),
            Make.Tile(3, "Dec 22 kept", header: true, dateHeader: "Dec 22, 2026"),
            Make.Tile(4, "Dec 22 skipped", dateHeader: "Dec 22, 2026", notInterested: true),
            Make.Tile(5, "Dec 22 also kept", dateHeader: "Dec 22, 2026"),
        ];
        var cut = Render();
        cut.WaitForElement(".tile");

        cut.FindAll(".date-header").Select(h => h.TextContent).Should().Equal("Dec 23, 2026", "Dec 22, 2026");
        Titles(cut).Should().Equal("Dec 23 kept", "Dec 23 skipped", "Dec 22 kept", "Dec 22 also kept", "Dec 22 skipped");
        cut.FindAll("details.not-interested-group").Should().HaveCount(2);
    }

    [Test]
    public void Thumbs_up_takes_back_not_interested_and_returns_the_story_to_the_feed()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "One", notInterested: true), Make.Tile(2, "Two")];
        var cut = Render();
        cut.WaitForElement(".not-interested-group .tile");
        cut.FindAll(".not-interested-group .tile button.not-interested").Should().BeEmpty();

        cut.Find(".not-interested-group .tile button.interested").Click();

        cut.WaitForAssertion(() => cut.FindAll(".not-interested-group").Should().BeEmpty());
        Reader.Interested.Should().ContainSingle().Which.Id.Should().Be(1);
        Titles(cut).Should().Equal("One", "Two");
        cut.FindAll(".tile")[0].ClassList.Should().NotContain("read");
    }

    // ---- Hidden mark as read ----

    [Test]
    public void Mark_as_read_controls_and_unread_first_are_hidden_by_default()
    {
        Ctx.Services.Configure<SkeinRss.Options.ReaderOptions>(o => o.TrackReadArticles = new SkeinRss.Options.ReaderOptions().TrackReadArticles);
        Reader.TileSource = (_, _) => [Make.Tile(1, "One")];
        var cut = Render("/all");
        cut.WaitForElement(".tile");

        cut.FindAll("button.mark-read").Should().BeEmpty();
        cut.FindAll("button[aria-label='Mark all as read']").Should().BeEmpty();
        cut.FindAll("button.switch").Should().BeEmpty();
    }

    [Test]
    public void Mark_all_as_read_stays_in_Today_when_read_articles_are_not_tracked()
    {
        Ctx.Services.Configure<SkeinRss.Options.ReaderOptions>(o => o.TrackReadArticles = false);
        Reader.TileSource = (_, _) => [Make.Tile(1, "One")];
        var cut = Render();
        cut.WaitForElement(".tile");

        cut.FindAll("button[aria-label='Mark all as read']").Should().ContainSingle();
        cut.FindAll("button.mark-read").Should().BeEmpty();
    }
    [Test]
    public void Mark_as_read_controls_and_unread_first_show_when_the_option_is_off()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "One")];
        var cut = Render();
        cut.WaitForElement(".tile");

        cut.FindAll("button.mark-read").Should().NotBeEmpty();
        cut.FindAll("button[aria-label='Mark all as read']").Should().ContainSingle();
        cut.FindAll("button.switch").Should().ContainSingle();
    }
    // ---- Unread first ----

    private int JsCalls(string identifier) => Ctx.JSInterop.Invocations.Count(i => i.Identifier == identifier);

    [Test]
    public void Unread_first_is_off_by_default()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "Read one", isRead: true), Make.Tile(2, "Unread one")];
        var cut = Render();
        cut.WaitForElement(".tile");
        Titles(cut).Should().Equal("Read one", "Unread one");
    }

    [Test]
    public void Unread_first_is_an_on_off_switch()
    {
        Reader.TileSource = (_, _) => [Make.Tile()];
        var cut = Render();
        cut.WaitForElement(".tile");

        cut.Find("button[role=switch]").GetAttribute("aria-checked").Should().Be("false");
        cut.Find("button[role=switch]").Click();
        cut.Find("button[role=switch]").GetAttribute("aria-checked").Should().Be("true");
        cut.Find("button[role=switch]").Click();
        cut.Find("button[role=switch]").GetAttribute("aria-checked").Should().Be("false");
    }

    [Test]
    public void Tiles_slide_to_their_new_place_when_a_story_is_read_with_unread_first_on()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "First"), Make.Tile(2, "Second")];
        var cut = Render();
        cut.WaitForElement(".tile");
        cut.Find("button[role=switch]").Click();
        cut.WaitForAssertion(() => JsCalls("skein.playTiles").Should().Be(1));

        cut.FindAll(".tile")[0].QuerySelector("button.mark-read")!.Click();

        cut.WaitForAssertion(() => JsCalls("skein.playTiles").Should().Be(2));
        JsCalls("skein.snapshotTiles").Should().Be(2);
    }

    [Test]
    public void Tiles_do_not_slide_when_unread_first_is_off()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "First"), Make.Tile(2, "Second")];
        var cut = Render();
        cut.WaitForElement(".tile");

        cut.FindAll(".tile")[0].QuerySelector("button.mark-read")!.Click();

        cut.WaitForAssertion(() => cut.FindAll(".tile")[0].ClassList.Should().Contain("read"));
        JsCalls("skein.snapshotTiles").Should().Be(0);
    }

    [Test]
    public void Unread_first_moves_read_stories_behind_unread_ones_in_order()
    {
        Reader.TileSource = (_, _) =>
        [
            Make.Tile(1, "A", isRead: true), Make.Tile(2, "B"), Make.Tile(3, "C", isRead: true), Make.Tile(4, "D"),
        ];
        var cut = Render();
        cut.WaitForElement(".tile");
        cut.Find("button[role=switch]").Click();
        Titles(cut).Should().Equal("B", "D", "A", "C");
    }

    [Test]
    public void A_story_drops_below_the_unread_ones_as_soon_as_it_is_read()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "First"), Make.Tile(2, "Second"), Make.Tile(3, "Third")];
        var cut = Render();
        cut.WaitForElement(".tile");
        cut.Find("button[role=switch]").Click();
        cut.FindAll(".tile")[0].QuerySelector("button.mark-read")!.Click();
        cut.WaitForAssertion(() => Titles(cut).Should().Equal("Second", "Third", "First"));
        cut.FindAll(".tile")[2].ClassList.Should().Contain("read");
    }

    [Test]
    public void Turning_unread_first_off_restores_the_original_order()
    {
        Reader.TileSource = (_, _) => [Make.Tile(1, "A", isRead: true), Make.Tile(2, "B")];
        var cut = Render();
        cut.WaitForElement(".tile");
        cut.Find("button[role=switch]").Click();
        cut.Find("button[role=switch]").Click();
        Titles(cut).Should().Equal("A", "B");
    }

    [Test]
    public void Unread_first_sorts_within_each_day_and_keeps_one_header_per_day()
    {
        Reader.TileSource = (_, _) =>
        [
            Make.Tile(1, "Dec 23 read", isRead: true, header: true, dateHeader: "Dec 23, 2026"),
            Make.Tile(2, "Dec 23 unread", dateHeader: "Dec 23, 2026"),
            Make.Tile(3, "Yesterday read", isRead: true, header: true, dateHeader: "Yesterday"),
            Make.Tile(4, "Yesterday skipped", header: false, dateHeader: "Yesterday", notInterested: true),
            Make.Tile(5, "Yesterday unread", dateHeader: "Yesterday"),
        ];
        var cut = Render();
        cut.WaitForElement(".tile");
        cut.Find("button[role=switch]").Click();
        cut.FindAll(".date-header").Select(h => h.TextContent.Trim()).Should().Equal("Dec 23, 2026", "Yesterday");
        Titles(cut).Should().Equal("Dec 23 unread", "Dec 23 read", "Yesterday unread", "Yesterday read", "Yesterday skipped");
        cut.FindAll("details.not-interested-group").Should().ContainSingle();
    }
    [Test]
    public void A_story_whose_day_header_moved_can_still_be_marked_read()
    {
        // With unread first, C moves to the top of its day and takes the day header, so the card holds a changed copy of the tile.
        Reader.TileSource = (_, _) =>
        [
            Make.Tile(1, "A", isRead: true, header: true, dateHeader: "Dec 23, 2026"),
            Make.Tile(3, "C", dateHeader: "Dec 23, 2026"),
            Make.Tile(2, "B", header: true, dateHeader: "Dec 22, 2026"),
        ];
        var cut = Render();
        cut.WaitForElement(".tile");
        cut.Find("button[role=switch]").Click();
        Titles(cut).Should().Equal("C", "A", "B");
        cut.FindAll(".tile")[0].QuerySelector("button.mark-read")!.Click();
        cut.WaitForAssertion(() => Titles(cut).Should().Equal("A", "C", "B"));
        cut.FindAll(".tile")[1].ClassList.Should().Contain("read");
        cut.FindAll(".tile")[1].QuerySelector("button.mark-read").Should().BeNull();
    }
}