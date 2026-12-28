using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SkeinRss.Data;
using SkeinRss.Services.Feeds;
using SkeinRss.Services.Search;

namespace SkeinRss.Tests.Integration;

public class FakeFeedFetcher : IFeedFetcher
{
    private readonly Dictionary<string, ParsedFeed> _feeds = new();
    private readonly HashSet<string> _failing = [];
    private int _fetchCount;

    public int FetchCount => _fetchCount;

    public void Set(string url, ParsedFeed feed) => _feeds[url] = feed;

    public void Fail(string url) => _failing.Add(url);

    public Task<FetchResult> FetchAsync(string url, string? etag, string? lastModified, CancellationToken ct)
    {
        Interlocked.Increment(ref _fetchCount);
        if (_failing.Contains(url))
        {
            throw new FeedFetchException("The server answered 500 Internal Server Error.");
        }

        return Task.FromResult(new FetchResult(false, _feeds[url], "\"etag\"", null));
    }

    public Task<DiscoveryResult> DiscoverAsync(string url, CancellationToken ct) =>
        _feeds.TryGetValue(url, out var feed)
            ? Task.FromResult(new DiscoveryResult(url, feed))
            : throw new FeedFetchException("No RSS or Atom feed was found at this address.");
}

/// <summary>Icons are not downloaded in tests. Every icon has the same color.</summary>
public class FakeAccentColorService : IAccentColorService
{
    public const string Color = "#7c3aed";
    public Task<AccentResult> ComputeAsync(string iconUrl, CancellationToken ct) =>
        Task.FromResult(new AccentResult(true, Color));
}

public class FakeSearchProvider : IFeedSearchProvider
{
    public Task<IReadOnlyList<FeedSearchHit>> SearchAsync(string query, int count, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FeedSearchHit>>(
        [
            new FeedSearchHit("feed/http://tech.test/rss", "http://tech.test/rss", "Tech Review", "desc",
                "http://tech.test", "http://tech.test/icon.png", ["tech", "science"], "en", 1000, 5),
        ]);
}

/// <summary>The whole web app on an in-memory server, with a temporary database and fake feeds.</summary>
public class AppFactory(
    bool allowRegistration = true, bool diagnostics = false, string? devSignInEmail = null, string environment = "Development")
    : WebApplicationFactory<Program>
{
    public const string Password = "Passw0rd!x";

    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"rssfeed-test-{Guid.NewGuid():N}.db");
    private int _users;

    public FakeFeedFetcher Fetcher { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("Auth:DevSignInEmail", devSignInEmail ?? "");
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={_dbPath};Pooling=False");
        builder.UseSetting("Auth:AllowRegistration", allowRegistration ? "true" : "false");
        // Tests drive refreshes themselves.
        builder.UseSetting("Feeds:BackgroundRefreshInterval", "00:00:00");
        builder.UseSetting("Diagnostics:Enabled", diagnostics ? "true" : "false");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IFeedFetcher>();
            services.AddSingleton<IFeedFetcher>(Fetcher);
            services.RemoveAll<IAccentColorService>();
            services.AddSingleton<IAccentColorService, FakeAccentColorService>();
            services.RemoveAll<IFeedSearchProvider>();
            services.AddSingleton<IFeedSearchProvider, FakeSearchProvider>();
        });
    }

    /// <summary>Creates an account directly in the database and returns its id.</summary>
    public async Task<string> CreateUserAsync(string? email = null)
    {
        email ??= $"user{Interlocked.Increment(ref _users)}@example.test";
        using var scope = Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = email, Email = email };
        (await users.CreateAsync(user, Password)).Succeeded.Should().BeTrue();
        return user.Id;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        foreach (var file in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
                // Best effort cleanup of the temp database.
            }
        }
    }
}
