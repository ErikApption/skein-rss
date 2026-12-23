using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using SkeinRss.Components.Account;
using SkeinRss.Components.Shared;

namespace SkeinRss.Tests.Components;

public class SourceIconTests : ComponentTests
{
    [Test]
    public void An_icon_address_shows_the_image_at_the_given_size()
    {
        var cut = Ctx.Render<SourceIcon>(p => p.Add(c => c.Src, "https://icons.test/a.png").Add(c => c.Size, 24));

        var img = cut.Find("img.source-icon");
        img.GetAttribute("src").Should().Be("https://icons.test/a.png");
        img.GetAttribute("style").Should().Contain("--s:24px");
        img.GetAttribute("referrerpolicy").Should().Be("no-referrer");
        img.GetAttribute("loading").Should().Be("lazy");
        img.GetAttribute("alt").Should().BeEmpty();
    }

    [Test]
    public void A_broken_image_hides_itself_and_leaves_the_tile_behind()
    {
        var cut = Ctx.Render<SourceIcon>(p => p.Add(c => c.Src, "https://icons.test/a.png"));

        cut.Find("img").GetAttribute("onerror").Should().Contain("visibility='hidden'");
    }

    [TestCase(null)]
    [TestCase("")]
    public void Without_an_icon_address_a_feed_glyph_is_shown(string? src)
    {
        var cut = Ctx.Render<SourceIcon>(p => p.Add(c => c.Src, src));

        cut.FindAll("img").Should().BeEmpty();
        cut.Find("span.source-icon.placeholder svg").Should().NotBeNull();
        cut.Find("span.source-icon").GetAttribute("style").Should().Contain("--s:20px", "20 is the default size");
    }
}

public class IconTests : ComponentTests
{
    [TestCase("calendar")]
    [TestCase("plus")]
    [TestCase("bookmark")]
    [TestCase("clock")]
    [TestCase("rss")]
    [TestCase("list")]
    [TestCase("check-check")]
    [TestCase("refresh")]
    [TestCase("sun")]
    [TestCase("moon")]
    [TestCase("log-out")]
    [TestCase("menu")]
    [TestCase("trash")]
    public void Every_icon_the_app_uses_draws_something(string name)
    {
        var cut = Ctx.Render<Icon>(p => p.Add(c => c.Name, name));

        var svg = cut.Find("svg.icon");
        svg.GetAttribute("aria-hidden").Should().Be("true");
        svg.Children.Should().NotBeEmpty();
    }

    [Test]
    public void An_unknown_name_gives_an_empty_icon_instead_of_failing()
    {
        var cut = Ctx.Render<Icon>(p => p.Add(c => c.Name, "no-such-icon"));

        cut.Find("svg.icon").Children.Should().BeEmpty();
    }

    [Test]
    public void Extra_classes_are_added()
    {
        var cut = Ctx.Render<Icon>(p => p.Add(c => c.Name, "sun").Add(c => c.Class, "icon-sun"));

        cut.Find("svg").ClassList.Should().Contain(new[] { "icon", "icon-sun" });
    }
}

public class RedirectToLoginTests : ComponentTests
{
    [Test]
    public void Sends_the_visitor_to_the_sign_in_page_with_a_full_page_load_and_the_way_back()
    {
        Nav.NavigateTo("/category/20?q=rust");

        Ctx.Render<RedirectToLogin>();

        var last = ((BunitNavigationManager)Nav).History.First();
        last.Uri.Should().Be("account/login?returnUrl=%2Fcategory%2F20%3Fq%3Drust");
        last.Options.ForceLoad.Should().BeTrue("the sign-in page is served by the server, outside of Blazor");
    }
}

public class ReturnUrlTests
{
    [TestCase("/", true)]
    [TestCase("/sources", true)]
    [TestCase("/category/20?x=1", true)]
    [TestCase("https://evil.example/", false)]
    [TestCase("//evil.example/", false)]
    [TestCase("/\\evil.example/", false)]
    [TestCase("javascript:alert(1)", false)]
    [TestCase("sources", false)]
    [TestCase("", false)]
    [TestCase(null, false)]
    public void Only_paths_on_this_site_are_local(string? url, bool local) =>
        ReturnUrl.IsLocal(url).Should().Be(local);

    [TestCase("/sources", "/sources")]
    [TestCase("https://evil.example/", "/")]
    [TestCase(null, "/")]
    public void Anything_else_goes_home(string? url, string expected) =>
        ReturnUrl.OrHome(url).Should().Be(expected);
}