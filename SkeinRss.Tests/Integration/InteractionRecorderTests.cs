using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Data;
using SkeinRss.Services.Analytics;

namespace SkeinRss.Tests.Integration;

/// <summary>The analytics table: opened stories and stories only marked read are stored apart.</summary>
[TestFixture]
public class InteractionRecorderTests
{
    private AppFactory _factory = null!;

    [SetUp]
    public void SetUp() => _factory = new AppFactory();

    [TearDown]
    public void TearDown() => _factory.Dispose();

    private async Task<long> AddItem(string title, string summary)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var feed = new Feed { Url = $"http://{Guid.NewGuid():N}.test/rss", Title = "Tech" };
        var item = new FeedItem { Feed = feed, Guid = "g", Title = title, Summary = summary, PublishedUtc = DateTime.UtcNow };
        db.FeedItems.Add(item);
        await db.SaveChangesAsync();
        return item.Id;
    }

    private async Task Record(string user, InteractionKind kind, params long[] itemIds)
    {
        using var scope = _factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IInteractionRecorder>().RecordAsync(user, kind, itemIds, default);
    }

    private async Task<List<ArticleInteraction>> Rows()
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>()
            .ArticleInteractions.Include(i => i.FeedItem).AsNoTracking().ToListAsync();
    }

    [Test]
    public async Task Opened_and_marked_read_are_stored_apart_and_point_to_the_item()
    {
        var user = await _factory.CreateUserAsync();
        var opened = await AddItem("Rust ships", "A new release.");
        var skipped = await AddItem("Other news", "Not for me.");
        await Record(user, InteractionKind.Opened, opened);
        await Record(user, InteractionKind.MarkedRead, skipped);

        var rows = await Rows();

        rows.Should().HaveCount(2);
        var open = rows.Single(r => r.Kind == InteractionKind.Opened);
        open.UserId.Should().Be(user);
        open.FeedItem!.Title.Should().Be("Rust ships");
        open.FeedItem.Summary.Should().Be("A new release.");
        rows.Single(r => r.Kind == InteractionKind.MarkedRead).FeedItemId.Should().Be(skipped);
    }

    [Test]
    public async Task Items_that_no_longer_exist_are_skipped_and_the_rest_is_stored()
    {
        var user = await _factory.CreateUserAsync();
        var item = await AddItem("Still here", "");

        await Record(user, InteractionKind.MarkedRead, item, 9999);

        (await Rows()).Should().ContainSingle().Which.FeedItemId.Should().Be(item);
    }

    [Test]
    public async Task Nothing_is_stored_for_an_empty_list()
    {
        var user = await _factory.CreateUserAsync();
        await Record(user, InteractionKind.MarkedRead);

        (await Rows()).Should().BeEmpty();
    }

    [Test]
    public async Task An_unknown_user_does_not_throw()
    {
        var item = await AddItem("T", "S");

        await Record("no-such-user", InteractionKind.Opened, item);

        (await Rows()).Should().BeEmpty();
    }

    [Test]
    public async Task Deleting_the_item_deletes_its_interactions()
    {
        var user = await _factory.CreateUserAsync();
        var item = await AddItem("Old", "");
        await Record(user, InteractionKind.Opened, item);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.FeedItems.Where(i => i.Id == item).ExecuteDeleteAsync();
        }

        (await Rows()).Should().BeEmpty();
    }
}