using Bunit;
using SkeinRss.Components.Shared;
using SkeinRss.Reader;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Components;

public class StoryCardTests : ComponentTests
{
    private IRenderedComponent<StoryCard> Render(
        StoryTile tile, Action<StoryTile>? onOpen = null, Action<StoryTile>? onToggle = null, Action<StoryTile>? onMarkRead = null) =>
        Ctx.Render<StoryCard>(p => p
            .Add(c => c.Tile, tile)
            .Add(c => c.OnOpen, onOpen ?? (_ => { }))
            .Add(c => c.OnToggleReadLater, onToggle ?? (_ => { }))
            .Add(c => c.OnMarkRead, onMarkRead ?? (_ => { })));

    // ---- The major source ----

    [Test]
    public void The_major_source_gives_the_headline_summary_and_preview()
    {
        var cut = Render(Make.Tile());

        var title = cut.Find(".tile-title a");
        title.TextContent.Should().Be("Rust ships a new release");
        title.GetAttribute("href").Should().Be("https://tech.test/rust");
        title.GetAttribute("target").Should().Be("_blank");
        title.GetAttribute("rel").Should().Be("noopener noreferrer");
        cut.Find(".tile-summary").TextContent.Should().Be("A summary of the release.");
        cut.Find(".tile-thumb img").GetAttribute("src").Should().Be("https://img.test/rust.jpg");
    }

    [Test]
    public void The_major_source_is_shown_with_its_icon_name_and_age()
    {
        var cut = Render(Make.Tile());

        var line = cut.Find(".tile-source");
        line.QuerySelector("img.source-icon")!.GetAttribute("src").Should().Be("https://icons.test/tech.png");
        line.TextContent.Trim().Should().Be("Tech Feed / 1h");
    }

    [Test]
    public void A_major_source_without_an_icon_gets_the_feed_placeholder()
    {
        var cut = Render(Make.Tile(icon: null));

        cut.Find(".tile-source .source-icon.placeholder svg").Should().NotBeNull();
        cut.FindAll(".tile-source img").Should().BeEmpty();
    }

    [Test]
    public void Without_a_preview_image_the_thumbnail_is_an_empty_tile()
    {
        var cut = Render(Make.Tile(image: null));

        cut.Find(".tile-thumb").Children.Should().BeEmpty();
    }

    [Test]
    public void A_story_without_a_link_shows_a_plain_headline()
    {
        var cut = Render(Make.Tile(link: null));

        cut.FindAll(".tile-title a").Should().BeEmpty();
        cut.Find(".tile-title").TextContent.Trim().Should().Be("Rust ships a new release");
    }

    [Test]
    public void An_empty_summary_is_left_out()
    {
        Render(Make.Tile(summary: "  ")).FindAll(".tile-summary").Should().BeEmpty();
    }

    [Test]
    public void Text_from_a_feed_is_encoded_not_run_as_markup()
    {
        var cut = Render(Make.Tile(title: "<script>alert(1)</script>", summary: "<img src=x onerror=alert(1)>"));

        cut.FindAll("script").Should().BeEmpty();
        cut.FindAll(".tile-summary img").Should().BeEmpty();
        cut.Find(".tile-title a").TextContent.Should().Be("<script>alert(1)</script>");
    }

    // ---- The other sources ----

    [Test]
    public void A_single_source_story_has_no_other_sources_section()
    {
        Render(Make.Tile()).FindAll(".cluster").Should().BeEmpty();
    }

    [Test]
    public void Each_other_source_shows_its_icon_name_age_and_own_headline()
    {
        var cut = Render(Make.Tile(others:
        [
            Make.Other(2, "BBC News", "Rust 1.99 released", icon: "https://icons.test/bbc.png", link: "https://bbc.test/rust", age: "25m"),
            Make.Other(3, "The Guardian", "New Rust version lands", icon: "https://icons.test/guardian.png", link: "https://guardian.test/rust", age: "2h"),
        ]));

        var rows = cut.FindAll(".cluster li");
        rows.Should().HaveCount(2);

        rows[0].QuerySelector("img.source-icon")!.GetAttribute("src").Should().Be("https://icons.test/bbc.png");
        rows[0].QuerySelector(".cluster-source")!.TextContent.Replace(" ", "").Should().Be("BBCNews/25m");
        rows[0].QuerySelector(".cluster-headline")!.TextContent.Should().Be("Rust 1.99 released");
        rows[0].QuerySelector("a")!.GetAttribute("href").Should().Be("https://bbc.test/rust");

        rows[1].QuerySelector("img.source-icon")!.GetAttribute("src").Should().Be("https://icons.test/guardian.png");
        rows[1].QuerySelector(".cluster-headline")!.TextContent.Should().Be("New Rust version lands");
    }

    [Test]
    public void Other_sources_open_in_a_new_tab_without_giving_the_opener_access()
    {
        var cut = Render(Make.Tile(others: [Make.Other(2, "BBC News", "Rust 1.99 released")]));

        var link = cut.Find(".cluster a");
        link.GetAttribute("target").Should().Be("_blank");
        link.GetAttribute("rel").Should().Be("noopener noreferrer");
    }

    [Test]
    public void An_other_source_without_an_icon_gets_the_placeholder_and_one_without_a_link_is_plain_text()
    {
        var cut = Render(Make.Tile(others: [Make.Other(2, "Quiet Feed", "No link here", icon: null, link: null)]));

        cut.Find(".cluster .source-icon.placeholder").Should().NotBeNull();
        cut.FindAll(".cluster a").Should().BeEmpty();
        cut.Find(".cluster span.cluster-item .cluster-headline").TextContent.Should().Be("No link here");
    }

    [Test]
    public void Up_to_three_other_sources_are_all_visible()
    {
        var cut = Render(Make.Tile(others: Enumerable.Range(2, 3).Select(i => Make.Other(i, $"Source {i}", $"Headline {i}")).ToArray()));

        cut.FindAll(".cluster > ul > li").Should().HaveCount(3);
        cut.FindAll(".cluster details").Should().BeEmpty();
    }

    [Test]
    public void More_than_three_others_fold_the_rest_into_a_count()
    {
        var cut = Render(Make.Tile(others: Enumerable.Range(2, 6).Select(i => Make.Other(i, $"Source {i}", $"Headline {i}")).ToArray()));

        cut.FindAll(".cluster > ul > li").Should().HaveCount(3);
        cut.Find(".cluster details summary").TextContent.Should().Be("3 more sources");
        cut.FindAll(".cluster details li").Select(li => li.QuerySelector(".cluster-headline")!.TextContent)
            .Should().Equal("Headline 5", "Headline 6", "Headline 7");
    }

    [Test]
    public void The_folded_count_is_singular_for_one_source()
    {
        var cut = Render(Make.Tile(others: Enumerable.Range(2, 4).Select(i => Make.Other(i, $"Source {i}", $"Headline {i}")).ToArray()));

        cut.Find(".cluster details summary").TextContent.Should().Be("1 more source");
    }

    // ---- State ----

    [Test]
    public void A_read_story_is_marked_so_it_can_be_dimmed()
    {
        Render(Make.Tile(isRead: true)).Find("article").ClassList.Should().Contain("read");
        Render(Make.Tile(isRead: false)).Find("article").ClassList.Should().NotContain("read");
    }

    [Test]
    public void The_save_button_shows_whether_the_story_is_saved()
    {
        Render(Make.Tile(isSaved: false)).Find(".tile-actions button").TextContent.Trim().Should().Be("Save for later");
        Render(Make.Tile(isSaved: true)).Find(".tile-actions button").TextContent.Trim().Should().Be("Saved");
    }

    // ---- Events ----

    [Test]
    public void Opening_the_headline_reports_the_story()
    {
        var opened = new List<StoryTile>();
        var tile = Make.Tile();

        Render(tile, onOpen: opened.Add).Find(".tile-title a").Click();

        opened.Should().ContainSingle().Which.Should().BeSameAs(tile);
    }

    [Test]
    public void Opening_another_source_counts_as_reading_the_story()
    {
        var opened = new List<StoryTile>();
        var tile = Make.Tile(others: [Make.Other(2, "BBC News", "Rust 1.99 released")]);

        Render(tile, onOpen: opened.Add).Find(".cluster a").Click();

        opened.Should().ContainSingle().Which.Should().BeSameAs(tile);
    }

    [Test]
    public void Saving_reports_the_story()
    {
        var toggled = new List<StoryTile>();
        var tile = Make.Tile();

        Render(tile, onToggle: toggled.Add).Find(".tile-actions button").Click();

        toggled.Should().ContainSingle().Which.Should().BeSameAs(tile);
    }

    [Test]
    public void The_source_line_carries_the_feeds_accent_color_for_both_themes()
    {
        var cut = Render(Make.Tile() with { AccentColor = "#ffff00" });
        var style = cut.Find(".tile-source").GetAttribute("style");
        style.Should().StartWith("--feed-l:#").And.Contain(";--feed-d:#");
    }

    [Test]
    public void Without_an_accent_color_the_source_line_has_no_style() =>
        Render(Make.Tile()).Find(".tile-source").HasAttribute("style").Should().BeFalse();

    [Test]
    public void Mark_as_read_sits_next_to_save_for_later_and_raises_its_event()
    {
        var tile = Make.Tile();
        var marked = new List<StoryTile>();
        var opened = new List<StoryTile>();
        var cut = Render(tile, onOpen: opened.Add, onMarkRead: marked.Add);
        var buttons = cut.FindAll(".tile-actions button").Select(b => b.TextContent.Trim()).ToList();
        buttons.Should().Equal("Save for later", "Mark as read");

        cut.Find(".tile-actions button.mark-read").Click();

        marked.Should().ContainSingle().Which.Should().BeSameAs(tile);
        opened.Should().BeEmpty("marking read is not opening");
    }

    [Test]
    public void A_read_story_has_no_mark_as_read_button() =>
        Render(Make.Tile(isRead: true)).FindAll(".tile-actions button.mark-read").Should().BeEmpty();

    // ---- Tags ----
    private static StoryTile Tagged(string[] topics, string[] places) => Make.Tile() with { Tags = new ArticleTags(topics, places) };

    [Test]
    public void The_tags_are_shown_right_under_the_headline_topics_then_places()
    {
        var cut = Render(Tagged(["Football", "Esports"], ["Manchester"]));

        cut.Find(".tile-title").NextElementSibling!.ClassList.Should().Contain("tile-tags");
        cut.FindAll(".tile-tag").Select(t => t.TextContent.Trim()).Should().Equal("Football", "Esports", "Manchester");
        cut.FindAll(".tile-tag.topic").Should().HaveCount(2);
        cut.FindAll(".tile-tag.place").Should().ContainSingle();
    }

    [Test]
    public void Only_places_have_a_pin()
    {
        var cut = Render(Tagged(["Football"], ["Manchester"]));

        cut.Find(".tile-tag.place svg").Should().NotBeNull();
        cut.FindAll(".tile-tag.topic svg").Should().BeEmpty();
    }

    [Test]
    public void Every_tag_has_its_own_color()
    {
        var cut = Render(Tagged(["World", "Sports", "Business", "AI", "Gaming"], ["Paris", "Berlin"]));

        var styles = cut.FindAll(".tile-tag").Select(t => t.GetAttribute("style")).ToList();
        styles.Should().OnlyContain(s => s!.Contains("--tag-l:") && s.Contains("--tag-d:"));
        styles.Should().OnlyHaveUniqueItems();
    }

    [Test]
    public void A_story_without_tags_has_no_tag_row()
    {
        Render(Make.Tile()).FindAll(".tile-tags").Should().BeEmpty();
        Render(Tagged([], [])).FindAll(".tile-tags").Should().BeEmpty();
    }
}