using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Data;
using SkeinRss.Options;
using SkeinRss.Reader;
using SkeinRss.Services.Feeds;
namespace SkeinRss.Tests.Unit;
/// <summary>The server's copy of the reading state: the user's interaction rows, on a real (in-memory) SQLite database.</summary>
public class ReaderStateStoreTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 12, 0, 0, DateTimeKind.Utc);
    private SqliteConnection _connection = null!;
    private ServiceProvider _provider = null!;
    private ReaderStateStore _store = null!;
    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now);
    }
    [SetUp]
    public async Task CreateDatabase()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        await _connection.OpenAsync();
        var services = new ServiceCollection();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_connection));
        _provider = services.BuildServiceProvider();
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Database.EnsureCreatedAsync();
            db.Users.AddRange(new AppUser { Id = "u1", UserName = "u1" }, new AppUser { Id = "u2", UserName = "u2" });
            db.Feeds.Add(new Feed { Id = 1, Url = "https://example.com/rss", Title = "Feed", IconUrl = "https://example.com/icon.png", AccentColor = "#112233" });
            db.FeedItems.AddRange(Enumerable.Range(1, 60).Select(i => new FeedItem
            {
                Id = i,
                FeedId = 1,
                Guid = "g" + i,
                Title = "Title " + i,
                Summary = i == 1 ? "<p>Fish &amp; chips</p>" : "Summary",
                SummaryIsHtml = i == 1,
                Link = "https://example.com/" + i,
                PublishedUtc = Now,
            }));
            await db.SaveChangesAsync();
        }
        _store = new ReaderStateStore(_provider.GetRequiredService<IServiceScopeFactory>(), new FixedTime());
    }
    [TearDown]
    public async Task DisposeDatabase()
    {
        await _provider.DisposeAsync();
        await _connection.DisposeAsync();
    }
    private async Task<List<ArticleInteraction>> Rows()
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<AppDbContext>().ArticleInteractions.AsNoTracking().OrderBy(i => i.Id).ToListAsync();
    }
    [Test]
    public async Task Opening_stores_the_lead_as_opened_and_the_other_sources_as_marked_read()
    {
        await _store.OpenAsync("u1", 1, [2, 3], default);
        (await Rows()).Select(r => (r.UserId, r.Kind, r.FeedItemId, r.OccurredUtc))
            .Should().Equal(
                ("u1", InteractionKind.Opened, 1L, Now),
                ("u1", InteractionKind.MarkedRead, 2L, Now),
                ("u1", InteractionKind.MarkedRead, 3L, Now));
        (await _store.LoadAsync("u1", default)).Read.Should().BeEquivalentTo(new long[] { 1, 2, 3 });
    }
    [Test]
    public async Task Marking_read_skips_items_that_are_read_already_and_items_that_are_gone()
    {
        await _store.MarkReadAsync("u1", [1, 2, 9999], default);
        await _store.MarkReadAsync("u1", [2, 3], default);
        (await Rows()).Select(r => r.FeedItemId).Should().Equal(1, 2, 3);
        (await _store.LoadAsync("u1", default)).Read.Should().BeEquivalentTo(new long[] { 1, 2, 3 });
        (await _store.LoadAsync("u2", default)).Read.Should().BeEmpty();
    }
    [Test]
    public async Task Seen_is_stored_once_per_item_and_does_not_make_it_read()
    {
        await _store.MarkSeenAsync("u1", 1, default);
        await _store.MarkSeenAsync("u1", 1, default);
        await _store.MarkSeenAsync("u1", 9999, default);
        (await Rows()).Select(r => (r.Kind, r.FeedItemId)).Should().Equal((InteractionKind.Seen, 1L));
        (await _store.LoadAsync("u1", default)).Read.Should().BeEmpty();
    }

    [Test]
    public async Task Not_interested_stores_the_lead_and_marks_the_other_sources_read()
    {
        await _store.NotInterestedAsync("u1", 1, [2], default);
        await _store.NotInterestedAsync("u1", 1, [2], default);

        (await Rows()).Select(r => (r.Kind, r.FeedItemId))
            .Should().Equal((InteractionKind.NotInterested, 1L), (InteractionKind.MarkedRead, 2L));
        (await _store.LoadAsync("u1", default)).Read.Should().BeEquivalentTo(new long[] { 1, 2 });
    }

    [Test]
    public async Task Not_interested_items_are_loaded_and_can_be_taken_back()
    {
        await _store.NotInterestedAsync("u1", 1, [], default);
        await _store.NotInterestedAsync("u1", 2, [], default);
        await _store.OpenAsync("u1", 2, [], default);
        (await _store.LoadAsync("u1", default)).NotInterested.Should().BeEquivalentTo(new long[] { 1, 2 });

        (await _store.UndoNotInterestedAsync("u1", [1, 2], default)).Should().Equal(1);

        var state = await _store.LoadAsync("u1", default);
        state.NotInterested.Should().BeEmpty();
        state.Read.Should().BeEquivalentTo(new long[] { 2 }, "the opened story stays read");
    }

    [Test]
    public async Task Marking_read_returns_only_the_items_it_marked()
    {
        await _store.OpenAsync("u1", 1, [], default);

        (await _store.MarkReadAsync("u1", [1, 2, 3, 9999], default)).Should().Equal(2, 3);
    }

    [Test]
    public async Task Undoing_mark_read_makes_the_items_unread_unless_they_were_opened_since()
    {
        var marked = await _store.MarkReadAsync("u1", [1, 2], default);
        await _store.OpenAsync("u1", 2, [], default);

        (await _store.UndoMarkReadAsync("u1", marked, default)).Should().Equal(1);
        (await _store.LoadAsync("u1", default)).Read.Should().BeEquivalentTo(new long[] { 2 });
        (await Rows()).Select(r => r.Kind).Should().Equal(InteractionKind.Opened);
    }

    [Test]
    public async Task Nothing_is_stored_for_an_empty_list()
    {
        await _store.MarkReadAsync("u1", [], default);
        (await Rows()).Should().BeEmpty();
    }
    [Test]
    public async Task Marking_a_large_list_read_works()
    {
        await _store.MarkReadAsync("u1", Enumerable.Range(1, 60).Select(i => (long)i).ToList(), default);
        (await _store.LoadAsync("u1", default)).Read.Should().HaveCount(60);
    }
    [Test]
    public async Task Recent_is_the_latest_opened_stories_and_a_reopened_story_moves_up()
    {
        await _store.OpenAsync("u1", 1, [], default);
        await _store.OpenAsync("u1", 2, [], default);
        await _store.OpenAsync("u1", 1, [], default);
        (await _store.LoadAsync("u1", default)).Recent.Select(a => a.Id).Should().Equal(1, 2);
    }
    [Test]
    public async Task Stories_marked_read_without_opening_are_not_in_recent()
    {
        await _store.MarkReadAsync("u1", [1], default);
        (await _store.LoadAsync("u1", default)).Recent.Should().BeEmpty();
    }
    [Test]
    public async Task Recent_keeps_only_the_newest_fifty()
    {
        await Enumerable.Range(1, 60).Aggregate(Task.CompletedTask, async (previous, i) =>
        {
            await previous;
            await _store.OpenAsync("u1", i, [], default);
        });
        var recent = (await _store.LoadAsync("u1", default)).Recent;
        recent.Should().HaveCount(ReaderState.MaxRecent);
        recent[0].Id.Should().Be(60);
    }
    [Test]
    public async Task Saved_stories_are_cut_from_the_item_and_its_feed()
    {
        await _store.ToggleReadLaterAsync("u1", 1, default);
        var article = (await _store.LoadAsync("u1", default)).ReadLater.Single();
        article.Title.Should().Be("Title 1");
        article.Summary.Should().Be("Fish & chips");
        article.Source.Should().Be("Feed");
        article.SourceIcon.Should().Be("https://example.com/icon.png");
        article.Link.Should().Be("https://example.com/1");
        article.AccentColor.Should().Be("#112233");
        article.Published.UtcDateTime.Should().Be(Now);
    }
    [Test]
    public async Task A_followed_source_shows_under_the_name_the_user_gave_it()
    {
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var category = new Category { UserId = "u1", Name = "Tech" };
            db.Subscriptions.Add(new Subscription { UserId = "u1", FeedId = 1, Category = category, CustomTitle = "My tech" });
            await db.SaveChangesAsync();
        }
        await _store.ToggleReadLaterAsync("u1", 1, default);
        await _store.ToggleReadLaterAsync("u2", 1, default);
        (await _store.LoadAsync("u1", default)).ReadLater.Single().Source.Should().Be("My tech");
        (await _store.LoadAsync("u2", default)).ReadLater.Single().Source.Should().Be("Feed");
    }
    [Test]
    public async Task Read_later_toggles_newest_first_and_per_user()
    {
        (await _store.ToggleReadLaterAsync("u1", 5, default)).Should().BeTrue();
        (await _store.ToggleReadLaterAsync("u1", 6, default)).Should().BeTrue();
        (await _store.LoadAsync("u1", default)).ReadLater.Select(a => a.Id).Should().Equal(6, 5);
        (await _store.ToggleReadLaterAsync("u1", 5, default)).Should().BeFalse();
        (await _store.LoadAsync("u1", default)).ReadLater.Select(a => a.Id).Should().Equal(6);
        (await _store.LoadAsync("u2", default)).ReadLater.Should().BeEmpty();
    }
    [Test]
    public async Task Saving_an_item_that_is_gone_saves_nothing()
    {
        (await _store.ToggleReadLaterAsync("u1", 9999, default)).Should().BeFalse();
        (await Rows()).Should().BeEmpty();
    }
    [Test]
    public async Task Saving_does_not_mark_the_story_read()
    {
        await _store.ToggleReadLaterAsync("u1", 1, default);
        (await _store.LoadAsync("u1", default)).Read.Should().BeEmpty();
    }
    [Test]
    public async Task Interactions_go_when_the_item_is_deleted()
    {
        await _store.OpenAsync("u1", 1, [2], default);
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.FeedItems.Where(i => i.Id == 1).ExecuteDeleteAsync();
        }
        (await _store.LoadAsync("u1", default)).Read.Should().BeEquivalentTo(new long[] { 2 });
    }
    [Test]
    public async Task The_retention_cleanup_keeps_items_a_user_saved_for_later()
    {
        await _store.ToggleReadLaterAsync("u1", 1, default);
        await _store.OpenAsync("u1", 2, [], default);
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await FeedRefreshService.PurgeOldItemsAsync(db, 1, Now.AddDays(1), default);
            (await db.FeedItems.CountAsync()).Should().Be(1);
            (await db.FeedItems.SingleAsync()).Id.Should().Be(1);
        }
        (await _store.LoadAsync("u1", default)).ReadLater.Select(a => a.Id).Should().Equal(1);
    }
    [Test]
    public async Task Importing_keeps_what_is_already_on_the_server_and_the_order_of_the_lists()
    {
        await _store.ToggleReadLaterAsync("u1", 5, default);
        SavedArticle Article(long id) => new(id, "", "", "", null, "", null, DateTimeOffset.UnixEpoch);
        var legacy = new ReaderSnapshot(new HashSet<long> { 1, 2, 9999 }, [Article(7), Article(6), Article(5)], [Article(3)]);
        await _store.ImportAsync("u1", legacy, default);
        await _store.ImportAsync("u1", legacy, default);
        var state = await _store.LoadAsync("u1", default);
        state.Read.Should().BeEquivalentTo(new long[] { 1, 2, 3 });
        state.ReadLater.Select(a => a.Id).Should().Equal(7, 6, 5);
        state.Recent.Select(a => a.Id).Should().Equal(3);
    }
}