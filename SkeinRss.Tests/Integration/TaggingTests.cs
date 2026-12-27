using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SkeinRss.Data;
using SkeinRss.Services.Feeds;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Integration;

/// <summary>Tags the way the model would, for the test's own words: "match" is Sports, anything else Business.</summary>
public sealed class FakeArticleTagger : IArticleTagger
{
    public bool IsAvailable { get; set; } = true;

    public int Calls { get; private set; }

    public IReadOnlyList<string?> Tag(IReadOnlyList<TagInput> articles)
    {
        Calls++;
        return [.. articles.Select(a => IsAvailable ? (a.Title.Contains("match") ? "Sports" : "Business") : null)];
    }
}

[TestFixture]
public class TaggingTests
{
    private AppFactory _factory = null!;
    private FakeArticleTagger _tagger = null!;
    private WebApplicationFactory<Program> _app = null!;

    [SetUp]
    public void SetUp()
    {
        _factory = new AppFactory();
        _tagger = new FakeArticleTagger();
        _app = _factory.WithWebHostBuilder(b => b.ConfigureServices(s =>
        {
            s.RemoveAll<IArticleTagger>();
            s.AddSingleton<IArticleTagger>(_tagger);
        }));
    }

    [TearDown]
    public void TearDown()
    {
        _app.Dispose();
        _factory.Dispose();
    }

    private static ParsedFeed Feed(params (string Guid, string Title)[] items) =>
        new("Outlet", "http://site.test", null,
            items.Select(i => new ParsedItem(i.Guid, i.Title, $"http://site.test/{i.Guid}", "Summary text.", false, null, null,
                DateTime.UtcNow.AddMinutes(-5))).ToList());

    private async Task<Updates> Updates(string user)
    {
        using var scope = _app.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IUpdatesService>().GetAsync(user, 1, default);
    }

    private async Task Follow(string user, string url)
    {
        using var scope = _app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISubscriptionManager>().AddAsync(user, url, ["news"], null, default);
    }

    private static IEnumerable<UpdatesItem> Leads(Updates updates) =>
        updates.Categories.SelectMany(c => c.Stories).Select(s => s.Lead);

    [Test]
    public async Task New_items_are_tagged_when_the_feed_is_refreshed()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed(("1", "Cup final match report"), ("2", "Quarterly earnings beat forecasts")));
        var user = await _factory.CreateUserAsync();
        await Follow(user, "http://a.test/rss");

        var leads = Leads(await Updates(user)).ToDictionary(l => l.Title, l => l.Tag);

        leads.Should().BeEquivalentTo(new Dictionary<string, string?>
        {
            ["Cup final match report"] = "Sports",
            ["Quarterly earnings beat forecasts"] = "Business",
        });
    }

    [Test]
    public async Task Items_stay_untagged_while_the_model_is_missing_and_get_tagged_once_it_is_there()
    {
        _tagger.IsAvailable = false;
        _factory.Fetcher.Set("http://a.test/rss", Feed(("1", "Cup final match report")));
        var user = await _factory.CreateUserAsync();
        await Follow(user, "http://a.test/rss");
        Leads(await Updates(user)).Single().Tag.Should().BeNull();

        _tagger.IsAvailable = true;
        await ExpireCache();

        Leads(await Updates(user)).Single().Tag.Should().Be("Sports");
    }

    [Test]
    public async Task A_tagged_item_is_not_sent_to_the_model_again()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed(("1", "Cup final match report")));
        var user = await _factory.CreateUserAsync();
        await Follow(user, "http://a.test/rss");
        await Updates(user);
        var callsAfterFirst = _tagger.Calls;

        await ExpireCache();
        await Updates(user);

        _tagger.Calls.Should().Be(callsAfterFirst);
    }

    private async Task ExpireCache()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.Feeds.ExecuteUpdateAsync(s => s.SetProperty(f => f.LastFetchedUtc, new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
    }
}