using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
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

    public Task<string?> FindPageImageAsync(string pageUrl, CancellationToken ct) => Task.FromResult<string?>(null);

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

/// <summary>No RSSHub route patterns are downloaded in tests.</summary>
public class FakeRssHubMatcher : IRssHubMatcher
{
    public Task<IReadOnlyList<RssHubMatch>> MatchAsync(string query, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<RssHubMatch>>([]);
}

/// <summary>Keeps the warnings and errors the app logs, so tests can check them.</summary>
public sealed class CapturedLogs : Microsoft.Extensions.Logging.ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<string> _lines = new();

    public IReadOnlyList<string> Lines => [.. _lines];

    public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => new Capture(_lines);

    public void Dispose()
    {
    }

    private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<string> lines) : Microsoft.Extensions.Logging.ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => level >= Microsoft.Extensions.Logging.LogLevel.Warning;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(level))
            {
                lines.Enqueue(formatter(state, exception));
            }
        }
    }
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

    /// <summary>Warnings and errors the app logged.</summary>
    public CapturedLogs Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.UseSetting("Auth:DevSignInEmail", devSignInEmail ?? "");
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={_dbPath};Pooling=False");
        builder.UseSetting("Auth:AllowRegistration", allowRegistration ? "true" : "false");
        // Tests drive refreshes themselves.
        builder.UseSetting("Feeds:BackgroundRefreshInterval", "00:00:00");
        builder.UseSetting("Diagnostics:Enabled", diagnostics ? "true" : "false");
        builder.ConfigureLogging(l => l.AddProvider(Logs));
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IFeedFetcher>();
            services.AddSingleton<IFeedFetcher>(Fetcher);
            services.RemoveAll<IAccentColorService>();
            services.AddSingleton<IAccentColorService, FakeAccentColorService>();
            services.RemoveAll<IFeedSearchProvider>();
            services.AddSingleton<IFeedSearchProvider, FakeSearchProvider>();
            services.RemoveAll<IRssHubMatcher>();
            services.AddSingleton<IRssHubMatcher, FakeRssHubMatcher>();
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
