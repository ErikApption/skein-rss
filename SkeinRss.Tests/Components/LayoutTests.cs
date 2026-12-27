using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Components;
using SkeinRss.Components.Layout;
using SkeinRss.Reader;

namespace SkeinRss.Tests.Components;

public class SidebarNavTests : ComponentTests
{
    private void WithFeeds() =>
        Reader.Sidebar =
        [
            Make.All(),
            Make.Category(20, "News"),
            Make.FeedItem(2, "BBC News", "https://icons.test/bbc.png"),
            Make.Category(10, "Tech"),
            Make.FeedItem(1, "Ars Technica"),
        ];

    [Test]
    public void The_fixed_entries_link_to_their_pages()
    {
        var cut = Ctx.Render<SidebarNav>();

        var links = cut.FindAll(".nav-item").ToDictionary(a => a.TextContent.Trim(), a => a.GetAttribute("href"));
        links["Today"].Should().Be("");
        links["Follow sources"].Should().Be("sources");
        links["Read later"].Should().Be("read-later");
        links["Recently read"].Should().Be("recent");
    }

    [Test]
    public void Categories_and_feeds_are_listed_with_their_links_and_icons()
    {
        WithFeeds();

        var cut = Ctx.Render<SidebarNav>();

        cut.Find("a[href=all]").TextContent.Trim().Should().Be("All");
        cut.Find("a.category[href='category/20']").TextContent.Trim().Should().Be("News");
        cut.Find("a.category[href='category/10']").TextContent.Trim().Should().Be("Tech");

        var bbc = cut.Find("a.feed[href='feed/2']");
        bbc.TextContent.Trim().Should().Be("BBC News");
        bbc.QuerySelector("img.source-icon")!.GetAttribute("src").Should().Be("https://icons.test/bbc.png");

        var ars = cut.Find("a.feed[href='feed/1']");
        ars.QuerySelector(".source-icon.placeholder").Should().NotBeNull("a feed without an icon gets the placeholder");
    }

    [Test]
    public void Feeds_appear_under_their_category_in_the_order_given()
    {
        WithFeeds();

        var cut = Ctx.Render<SidebarNav>();

        cut.FindAll(".nav-item.category, .nav-item.feed").Select(a => a.TextContent.Trim())
            .Should().Equal("News", "BBC News", "Tech", "Ars Technica");
    }

    [Test]
    public void The_current_page_is_highlighted()
    {
        Nav.NavigateTo("/read-later");

        var cut = Ctx.Render<SidebarNav>();

        cut.FindAll(".nav-item.active").Select(a => a.TextContent.Trim()).Should().Equal("Read later");
    }

    [Test]
    public void Today_is_highlighted_only_on_the_home_page()
    {
        var cut = Ctx.Render<SidebarNav>();

        cut.FindAll(".nav-item.active").Select(a => a.TextContent.Trim()).Should().Equal("Today");
    }

    [Test]
    public void While_feeds_load_placeholders_are_shown()
    {
        Reader.Gate = new TaskCompletionSource();
        WithFeeds();

        var cut = Ctx.Render<SidebarNav>();

        cut.FindAll(".nav-item.feed").Should().BeEmpty();
        cut.FindAll("[class*='animate-pulse']").Should().NotBeEmpty();

        Reader.Gate.SetResult();
        cut.WaitForAssertion(() => cut.FindAll(".nav-item.feed").Should().HaveCount(2));
        cut.FindAll("[class*='animate-pulse']").Should().BeEmpty();
    }

    [Test]
    public void The_list_reloads_when_sources_change()
    {
        WithFeeds();
        var cut = Ctx.Render<SidebarNav>();
        cut.FindAll(".nav-item.feed").Should().HaveCount(2);

        Reader.Sidebar = [.. Reader.Sidebar, Make.FeedItem(3, "New Feed")];
        Reader.RaiseSourcesChanged();

        cut.WaitForAssertion(() => cut.FindAll(".nav-item.feed").Should().HaveCount(3));
        Reader.SidebarRequests.Should().Be(2);
    }

    [Test]
    public void A_failed_load_leaves_the_list_empty_instead_of_breaking_the_page()
    {
        Reader.SidebarError = new ReaderException("The server could not be reached.");

        var cut = Ctx.Render<SidebarNav>();

        cut.FindAll(".nav-item.feed").Should().BeEmpty();
        cut.FindAll("[class*='animate-pulse']").Should().BeEmpty();
        cut.Find(".nav-item[href=sources]").Should().NotBeNull();
    }

    [Test]
    public void The_signed_in_account_is_shown()
    {
        var cut = Ctx.Render<SidebarNav>();

        cut.Find(".sidebar-footer .who").TextContent.Should().Be("reader@example.test");
    }

    [Test]
    public void Sign_out_is_a_link_to_the_server_rendered_sign_out_page()
    {
        var cut = Ctx.Render<SidebarNav>();

        cut.Find("a[aria-label='Sign out']").GetAttribute("href").Should().Be("account/logout");
    }

    [Test]
    public void The_theme_button_asks_the_browser_to_switch()
    {
        var cut = Ctx.Render<SidebarNav>();

        cut.Find("button[aria-label='Toggle dark mode']").Click();

        Ctx.JSInterop.VerifyInvoke("skein.toggleTheme");
    }

    [Test]
    public async Task Stops_listening_when_removed()
    {
        var cut = Ctx.Render<SidebarNav>();
        var before = Reader.SidebarRequests;

        await Ctx.DisposeComponentsAsync();
        Reader.RaiseSourcesChanged();

        Reader.SidebarRequests.Should().Be(before);
    }
}

public class MainLayoutTests : ComponentTests
{
    private IRenderedComponent<MainLayout> Render() =>
        Ctx.Render<MainLayout>(p => p.Add(l => l.Body, (RenderFragment)(b => b.AddMarkupContent(0, "<p id=\"page\">Page body</p>"))));

    [Test]
    public void Shows_the_navigation_and_the_page()
    {
        var cut = Render();

        cut.Find("aside.sidebar nav").Should().NotBeNull();
        cut.Find("main.content #page").TextContent.Should().Be("Page body");
    }

    [Test]
    public void The_menu_button_opens_and_closes_the_sidebar_on_small_screens()
    {
        var cut = Render();
        cut.Find(".shell").ClassList.Should().NotContain("menu-open");

        cut.Find("button[aria-label='Open menu']").Click();
        cut.Find(".shell").ClassList.Should().Contain("menu-open");

        cut.Find("button[aria-label='Open menu']").Click();
        cut.Find(".shell").ClassList.Should().NotContain("menu-open");
    }

    [Test]
    public void Going_to_another_page_closes_the_menu()
    {
        var cut = Render();
        cut.Find("button[aria-label='Open menu']").Click();
        cut.Find(".shell").ClassList.Should().Contain("menu-open");

        Nav.NavigateTo("/sources");

        cut.WaitForAssertion(() => cut.Find(".shell").ClassList.Should().NotContain("menu-open"));
    }
}

public class RoutesTests : ComponentTests
{
    [Test]
    public void A_signed_out_visitor_is_sent_to_sign_in_and_back()
    {
        Auth.SetNotAuthorized();
        Nav.NavigateTo("/sources");

        Ctx.Render<Routes>();

        var last = ((BunitNavigationManager)Nav).History.First();
        last.Uri.Should().Be("account/login?returnUrl=%2Fsources");
        last.Options.ForceLoad.Should().BeTrue();
    }

    [Test]
    public void A_signed_in_reader_gets_the_page_inside_the_layout()
    {
        Nav.NavigateTo("/sources");

        var cut = Ctx.Render<Routes>();

        cut.Find("aside.sidebar").Should().NotBeNull();
        cut.Find("main.content h1").TextContent.Should().Be("Follow sources");
    }

    [Test]
    public void The_home_page_is_the_story_list()
    {
        var cut = Ctx.Render<Routes>();

        cut.Find("main.content h1").TextContent.Should().Be("Today");
    }

    [Test]
    public void An_unknown_address_says_so_inside_the_layout()
    {
        Nav.NavigateTo("/no/such/page");

        var cut = Ctx.Render<Routes>();

        cut.Find("main.content h1").TextContent.Should().Be("Page not found");
        cut.Find("aside.sidebar").Should().NotBeNull();
    }
}
