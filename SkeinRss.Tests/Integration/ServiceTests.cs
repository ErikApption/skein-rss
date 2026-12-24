using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Services.Feeds;

namespace SkeinRss.Tests.Integration;

/// <summary>Following and reading feeds against a real database, with fake feeds on the network side.</summary>
[TestFixture]
public class ServiceTests
{
    private AppFactory _factory = null!;

    [SetUp]
    public void SetUp() => _factory = new AppFactory();

    [TearDown]
    public void TearDown() => _factory.Dispose();

    private static ParsedFeed Feed(string title, params (string Guid, string Title, string Summary, int MinutesAgo, string? Image)[] items) =>
        new(title, "http://site.test", null,
            items.Select(i => new ParsedItem(i.Guid, i.Title, $"http://site.test/{i.Guid}", i.Summary, false, null, i.Image,
                DateTime.UtcNow.AddMinutes(-i.MinutesAgo))).ToList());

    /// <summary>Each call gets its own scope, like each operation of the web UI does.</summary>
    private async Task<T> InScope<T>(Func<ISubscriptionManager, IUpdatesService, Task<T>> action)
    {
        using var scope = _factory.Services.CreateScope();
        return await action(
            scope.ServiceProvider.GetRequiredService<ISubscriptionManager>(),
            scope.ServiceProvider.GetRequiredService<IUpdatesService>());
    }

    private Task<SubscriptionInfo> Add(string user, string url, params string[] topics) =>
        InScope((subs, _) => subs.AddAsync(user, url, topics, null, default));

    private Task<Updates> GetUpdates(string user, int days = 1) =>
        InScope((_, updates) => updates.GetAsync(user, days, default));

    private Task<IReadOnlyList<SubscriptionInfo>> List(string user) =>
        InScope((subs, _) => subs.ListAsync(user, default));

    [Test]
    public async Task Subscribe_autocategorizes_and_is_idempotent()
    {
        _factory.Fetcher.Set("http://tech.test/rss", Feed("Tech Review"));
        var user = await _factory.CreateUserAsync();

        var first = await Add(user, "http://tech.test/rss", "tech");
        var second = await Add(user, "http://tech.test/rss");

        first.CategoryName.Should().Be("Technology");
        first.CategoryIsAuto.Should().BeTrue();
        second.SubscriptionId.Should().Be(first.SubscriptionId);
        (await List(user)).Should().ContainSingle();
    }

    [Test]
    public async Task Manual_category_overrides_the_auto_category()
    {
        _factory.Fetcher.Set("http://tech.test/rss", Feed("Tech Review"));
        var user = await _factory.CreateUserAsync();
        var sub = await Add(user, "http://tech.test/rss", "tech");

        var moved = await InScope((subs, _) => subs.SetCategoryAsync(user, sub.SubscriptionId, "Work", default));

        moved.CategoryName.Should().Be("Work");
        moved.CategoryIsAuto.Should().BeFalse();
    }

    [Test]
    public async Task An_empty_category_name_is_invalid()
    {
        _factory.Fetcher.Set("http://tech.test/rss", Feed("Tech Review"));
        var user = await _factory.CreateUserAsync();
        var sub = await Add(user, "http://tech.test/rss");

        var act = () => InScope((subs, _) => subs.SetCategoryAsync(user, sub.SubscriptionId, "  ", default));

        (await act.Should().ThrowAsync<SubscriptionException>()).Which.Failure.Should().Be(SubscriptionFailure.InvalidArgument);
    }

    [Test]
    public async Task Adding_an_address_without_a_feed_is_not_found()
    {
        var user = await _factory.CreateUserAsync();

        var act = () => Add(user, "http://nothing.test/");

        (await act.Should().ThrowAsync<SubscriptionException>()).Which.Failure.Should().Be(SubscriptionFailure.NotFound);
    }

    [Test]
    public async Task Adding_a_non_http_url_is_invalid()
    {
        var user = await _factory.CreateUserAsync();

        var act = () => Add(user, "file:///etc/passwd");

        (await act.Should().ThrowAsync<SubscriptionException>()).Which.Failure.Should().Be(SubscriptionFailure.InvalidArgument);
    }

    [Test]
    public async Task Updates_refresh_once_then_serve_the_cache_and_group_similar_items_into_a_story()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed("Outlet A",
            ("a1", "Central bank raises interest rates to 5 percent", "The central bank announced a rate increase citing inflation.", 60, null),
            ("a2", "Slow cooked tomato soup recipe", "Tomatoes, basil and garlic.", 50, null)));
        _factory.Fetcher.Set("http://b.test/rss", Feed("Outlet B",
            ("b1", "Interest rates raised by central bank amid inflation", "Inflation pushed the central bank to raise rates to 5 percent.", 30, "http://img.test/b1.jpg")));
        var user = await _factory.CreateUserAsync();
        await Add(user, "http://a.test/rss", "news");
        await Add(user, "http://b.test/rss", "news");

        var first = await GetUpdates(user);
        var fetchesAfterFirst = _factory.Fetcher.FetchCount;
        var second = await GetUpdates(user);

        fetchesAfterFirst.Should().Be(2);
        _factory.Fetcher.FetchCount.Should().Be(2, "the second call must use the cache");
        second.Categories.Should().BeEquivalentTo(first.Categories);
        first.Feeds.Should().HaveCount(2);
        first.Feeds.Should().OnlyContain(f => f.CategoryName == "News");

        var stories = first.Categories.Single().Stories;
        stories.Should().HaveCount(2);
        var composite = stories.Single(s => s.Alternates.Count > 0);
        composite.Lead.ImageUrl.Should().Be("http://img.test/b1.jpg");
        composite.Alternates.Single().Title.Should().Contain("Central bank");
        composite.Lead.SubscriptionId.Should().NotBe(composite.Alternates.Single().SubscriptionId);
    }

    [Test]
    public async Task A_failing_feed_is_reported_and_does_not_fail_the_call()
    {
        _factory.Fetcher.Set("http://ok.test/rss", Feed("OK", ("o1", "Fine item", "text", 5, null)));
        _factory.Fetcher.Set("http://bad.test/rss", Feed("Bad"));
        var user = await _factory.CreateUserAsync();
        await Add(user, "http://ok.test/rss");
        await Add(user, "http://bad.test/rss");
        _factory.Fetcher.Fail("http://bad.test/rss");

        var updates = await GetUpdates(user);

        updates.Errors.Should().ContainSingle().Which.FeedUrl.Should().Be("http://bad.test/rss");
        updates.Categories.SelectMany(c => c.Stories).Should().ContainSingle();
    }

    [Test]
    public async Task Days_window_filters_items()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed("A",
            ("new", "Fresh news today", "x", 60, null),
            ("old", "Old news from three days ago", "y", 60 * 24 * 3, null)));
        var user = await _factory.CreateUserAsync();
        await Add(user, "http://a.test/rss");

        var oneDay = await GetUpdates(user, days: 1);
        var week = await GetUpdates(user, days: 7);

        oneDay.Categories.SelectMany(c => c.Stories).Should().ContainSingle();
        week.Categories.SelectMany(c => c.Stories).Should().HaveCount(2);
    }

    [Test]
    public async Task Users_cannot_see_or_remove_each_others_subscriptions()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed("A", ("a1", "Item", "x", 5, null)));
        var alice = await _factory.CreateUserAsync();
        var bob = await _factory.CreateUserAsync();
        var sub = await Add(alice, "http://a.test/rss");

        (await List(bob)).Should().BeEmpty();
        var act = () => InScope(async (subs, _) =>
        {
            await subs.RemoveAsync(bob, sub.SubscriptionId, default);
            return true;
        });
        (await act.Should().ThrowAsync<SubscriptionException>()).Which.Failure.Should().Be(SubscriptionFailure.NotFound);
        (await GetUpdates(bob)).Categories.Should().BeEmpty();
        (await List(alice)).Should().ContainSingle();
    }

    [Test]
    public async Task Removing_a_subscription_removes_it_and_its_empty_auto_category()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed("A", ("a1", "Item", "x", 5, null)));
        var user = await _factory.CreateUserAsync();
        var sub = await Add(user, "http://a.test/rss");

        await InScope(async (subs, _) =>
        {
            await subs.RemoveAsync(user, sub.SubscriptionId, default);
            return true;
        });

        (await List(user)).Should().BeEmpty();
        (await GetUpdates(user)).Feeds.Should().BeEmpty();
    }

    [Test]
    public async Task The_first_read_of_a_feed_already_has_its_accent_color()
    {
        _factory.Fetcher.Set("http://tech.test/rss", Feed("Tech Review", ("a", "Hello", "World", 5, null)));
        var user = await _factory.CreateUserAsync();
        await Add(user, "http://tech.test/rss");
        var updates = await GetUpdates(user);
        updates.Feeds.Single().AccentColor.Should().Be(FakeAccentColorService.Color);
    }

    [Test]
    public async Task A_refresh_with_new_items_notifies_listeners_once_and_only_then()
    {
        var notifier = _factory.Services.GetRequiredService<IFeedUpdateNotifier>();
        var heard = new List<IReadOnlyCollection<long>>();
        notifier.FeedsUpdated += ids => heard.Add(ids);
        _factory.Fetcher.Set("http://tech.test/rss", Feed("Tech Review", ("a", "First", "One", 5, null)));
        var user = await _factory.CreateUserAsync();
        await Add(user, "http://tech.test/rss");
        var feedId = (await GetUpdates(user)).Feeds.Single().FeedId;
        heard.Clear();

        // Nothing new: a forced refresh of the same content stays quiet.
        await ExpireAsync();
        await GetUpdates(user);
        heard.Should().BeEmpty();

        _factory.Fetcher.Set("http://tech.test/rss", Feed("Tech Review", ("a", "First", "One", 5, null), ("b", "Second", "Two", 1, null)));
        await ExpireAsync();
        await GetUpdates(user);
        heard.Should().ContainSingle().Which.Should().Equal(feedId);
    }

    private async Task ExpireAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SkeinRss.Data.AppDbContext>();
        foreach (var feed in db.Feeds)
        {
            feed.LastFetchedUtc = DateTime.UtcNow.AddDays(-1);
        }
        await db.SaveChangesAsync();
    }
}