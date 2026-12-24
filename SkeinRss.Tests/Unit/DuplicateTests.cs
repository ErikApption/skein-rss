using SkeinRss.Data;
using SkeinRss.Services.Feeds;
namespace SkeinRss.Tests.Unit;
public class DuplicateTests
{
    private static FeedItem Item(long id, long feed, string title, string summary, string? image = null) =>
        new() { Id = id, FeedId = feed, Title = title, Summary = summary, ImageUrl = image };
    [Test]
    public void Same_title_and_summary_in_two_feeds_is_kept_once()
    {
        var rows = UpdatesService.RemoveDuplicates([Item(2, 2, "A", "s"), Item(1, 1, "A", "s")]);
        rows.Select(r => r.Id).Should().Equal(1);
    }
    [Test]
    public void The_copy_with_an_image_wins()
    {
        var rows = UpdatesService.RemoveDuplicates([Item(1, 1, "A", "s"), Item(2, 2, "A", "s", "https://x.test/i.jpg")]);
        rows.Select(r => r.Id).Should().Equal(2);
    }
    [Test]
    public void A_different_summary_or_title_is_not_a_duplicate()
    {
        var rows = UpdatesService.RemoveDuplicates([Item(1, 1, "A", "s"), Item(2, 2, "A", "t"), Item(3, 3, "B", "s")]);
        rows.Should().HaveCount(3);
    }

    [TestCase("https://cdn.test/i.png", "https://site.test/a", "https://cdn.test/i.png")]
    [TestCase("", "https://www.windowscentral.com/feeds.xml", "https://www.windowscentral.com/favicon.ico")]
    [TestCase(null, "https://site.test:8080/x/y", "https://site.test:8080/favicon.ico")]
    [TestCase("", "", null)]
    [TestCase(null, "javascript:alert(1)", null)]
    public void A_feed_without_an_icon_gets_its_sites_favicon(string? icon, string? site, string? expected) =>
        SkeinRss.Reader.ReaderService.IconOrFavicon(icon, site).Should().Be(expected);
}