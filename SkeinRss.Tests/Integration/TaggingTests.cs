using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SkeinRss.Data;
using SkeinRss.Services.Feeds;
using SkeinRss.Services.Tagging;
using SkeinRss.Tests.Unit;

namespace SkeinRss.Tests.Integration;

/// <summary>The tagging queue against a real database: refresh, background runs, storage, and what the reader gets.</summary>
[TestFixture]
public class TaggingTests
{
    private AppFactory _factory = null!;
    private WebApplicationFactory<Program> _app = null!;
    private FakeCoarse _coarse = null!;
    private FakeScorer _scorer = null!;
    private FakePlaces _places = null!;
    private readonly List<IReadOnlyCollection<long>> _notified = [];

    [SetUp]
    public void SetUp()
    {
        _factory = new AppFactory();
        _coarse = new FakeCoarse("Sports");
        // Football fits sports articles, nothing else reaches the threshold.
        _scorer = new FakeScorer(h => h.Contains("soccer", StringComparison.Ordinal) ? 0.95 : 0.1);
        _places = new FakePlaces("Manchester");
        _app = CreateApp();
    }

    /// <summary>The app with the fake models. The real ones are never loaded.</summary>
    private WebApplicationFactory<Program> CreateApp(int maxItemsPerRun = 25)
    {
        var app = _factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Tagging:MaxItemsPerRun", maxItemsPerRun.ToString(System.Globalization.CultureInfo.InvariantCulture));
            b.ConfigureServices(s =>
            {
                s.RemoveAll<IArticleTagger>();
                s.RemoveAll<IZeroShotScorer>();
                s.RemoveAll<IPlaceExtractor>();
                s.AddSingleton<IArticleTagger>(_coarse);
                s.AddSingleton<IZeroShotScorer>(_scorer);
                s.AddSingleton<IPlaceExtractor>(_places);
            });
        });
        _notified.Clear();
        app.Services.GetRequiredService<IFeedUpdateNotifier>().FeedsUpdated += ids => _notified.Add(ids);
        return app;
    }

    [TearDown]
    public void TearDown()
    {
        _app.Dispose();
        _factory.Dispose();
    }

    private static ParsedFeed Feed(params (string Guid, string Title, int MinutesAgo)[] items) =>
        new("Outlet", "http://site.test", null,
            items.Select(i => new ParsedItem(i.Guid, i.Title, $"http://site.test/{i.Guid}", "Summary text.", false, null, null,
                DateTime.UtcNow.AddMinutes(-i.MinutesAgo))).ToList());

    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _app.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    private Task<Updates> Updates(string user) =>
        InScope(s => s.GetRequiredService<IUpdatesService>().GetAsync(user, 1, default));

    private Task<SubscriptionInfo> Follow(string user, string url) =>
        InScope(s => s.GetRequiredService<ISubscriptionManager>().AddAsync(user, url, ["news"], null, default));

    private Task<int> RunWorker() => _app.Services.GetRequiredService<ITaggingRunner>().RunOnceAsync(default);

    private Task<List<FeedItem>> Items() =>
        InScope(s => s.GetRequiredService<AppDbContext>().FeedItems.AsNoTracking().Include(i => i.Tags).OrderBy(i => i.Id).ToListAsync());

    private static IEnumerable<UpdatesItem> Leads(Updates updates) =>
        updates.Categories.SelectMany(c => c.Stories).Select(s => s.Lead);

    private async Task<string> UserWithFeed(params (string Guid, string Title, int MinutesAgo)[] items)
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed(items));
        var user = await _factory.CreateUserAsync();
        await Follow(user, "http://a.test/rss");
        return user;
    }

    [Test]
    public async Task A_refresh_stores_items_without_running_any_model()
    {
        var user = await UserWithFeed(("1", "Cup final match report", 5));

        var leads = Leads(await Updates(user)).ToList();

        leads.Should().ContainSingle().Which.Tags.Should().BeNull();
        _coarse.Calls.Should().Be(0);
        _scorer.Asked.Should().BeEmpty();
        _places.Texts.Should().BeEmpty();
    }

    [Test]
    public async Task The_worker_tags_new_items_and_the_reader_then_shows_topics_and_places()
    {
        var user = await UserWithFeed(("1", "Cup final match report", 5));
        await Updates(user);
        _notified.Clear();

        (await RunWorker()).Should().Be(1);

        var tags = Leads(await Updates(user)).Single().Tags!;
        tags.Topics.Should().Equal("Football");
        tags.Places.Should().Equal("Manchester");
        var item = (await Items()).Single();
        item.Tag.Should().Be("Sports");
        item.TaggedUtc.Should().NotBeNull();
        _notified.Should().ContainSingle("the worker tells open pages to reload").Which.Should().Equal(item.FeedId);
    }

    [Test]
    public async Task A_run_takes_the_newest_items_first_up_to_the_cap()
    {
        _app.Dispose();
        _app = CreateApp(maxItemsPerRun: 2);
        var user = await UserWithFeed(("old", "Old", 50), ("new", "New", 5), ("mid", "Middle", 20));
        await Updates(user);

        (await RunWorker()).Should().Be(2);

        (await Items()).Where(i => i.TaggedUtc != null).Select(i => i.Guid).Should().BeEquivalentTo(["new", "mid"]);
        (await RunWorker()).Should().Be(1);
        (await RunWorker()).Should().Be(0);
    }

    [Test]
    public async Task A_tagged_item_is_not_tagged_again()
    {
        var user = await UserWithFeed(("1", "Cup final match report", 5));
        await Updates(user);
        await RunWorker();
        var asked = _scorer.Asked.Count;

        (await RunWorker()).Should().Be(0);

        _scorer.Asked.Should().HaveCount(asked);
    }

    [Test]
    public async Task A_failing_item_is_retried_until_the_attempts_cap_then_left_alone()
    {
        var user = await UserWithFeed(("1", "Cup final match report", 5));
        await Updates(user);
        _places.Throws = true;

        var taken = new[] { await RunWorker(), await RunWorker(), await RunWorker(), await RunWorker() };

        taken.Should().Equal(1, 1, 1, 0);
        var item = (await Items()).Single();
        item.TagAttempts.Should().Be(3);
        item.TaggedUtc.Should().BeNull();
        item.Tags.Should().BeEmpty();
    }

    [Test]
    public async Task Without_models_the_worker_does_nothing()
    {
        _scorer.IsAvailable = false;
        _places.IsAvailable = false;
        var user = await UserWithFeed(("1", "Cup final match report", 5));
        await Updates(user);

        (await RunWorker()).Should().Be(0);

        (await Items()).Single().TaggedUtc.Should().BeNull();
    }

    [Test]
    public async Task Retagging_replaces_the_tags_and_reuses_the_stored_class()
    {
        var user = await UserWithFeed(("1", "Cup final match report", 5));
        await Updates(user);
        await RunWorker();
        await InScope(s => s.GetRequiredService<AppDbContext>().FeedItems.ExecuteUpdateAsync(u => u.SetProperty(i => i.TaggedUtc, (DateTime?)null)));
        var coarseCalls = _coarse.Calls;

        await RunWorker();

        _coarse.Calls.Should().Be(coarseCalls, "the stored class is reused");
        var item = (await Items()).Single();
        item.Tags.Select(t => (t.Kind, t.Name)).Should().Equal((ItemTagKind.Topic, "Football"), (ItemTagKind.Place, "Manchester"));
    }

    [Test]
    public async Task Purging_an_item_deletes_its_tags()
    {
        var user = await UserWithFeed(("1", "Cup final match report", 5));
        await Updates(user);
        await RunWorker();
        var feedId = (await Items()).Single().FeedId;

        await InScope(s => FeedRefreshService.PurgeOldItemsAsync(s.GetRequiredService<AppDbContext>(), feedId, DateTime.UtcNow.AddDays(1), default));

        (await InScope(s => s.GetRequiredService<AppDbContext>().ItemTags.CountAsync())).Should().Be(0);
    }

    [Test]
    public async Task Saved_stories_carry_their_tags()
    {
        var user = await UserWithFeed(("1", "Cup final match report", 5));
        await Updates(user);
        await RunWorker();
        var itemId = (await Items()).Single().Id;
        var store = _app.Services.GetRequiredService<SkeinRss.Reader.IReaderStateStore>();
        await store.ToggleReadLaterAsync(user, itemId, default);

        var snapshot = await store.LoadAsync(user, default);

        snapshot.ReadLater.Single().Tags!.Topics.Should().Equal("Football");
        snapshot.ReadLater.Single().Tags!.Places.Should().Equal("Manchester");
    }
}
