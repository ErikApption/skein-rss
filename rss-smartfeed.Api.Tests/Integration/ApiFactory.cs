using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenIddict.Validation.AspNetCore;
using RssSmartfeed.Api.Services.Feeds;
using RssSmartfeed.Api.Services.Search;

namespace RssSmartfeed.Api.Tests.Integration;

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

public class FakeSearchProvider : IFeedSearchProvider
{
    public Task<IReadOnlyList<FeedSearchHit>> SearchAsync(string query, int count, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<FeedSearchHit>>(
        [
            new FeedSearchHit("feed/http://tech.test/rss", "http://tech.test/rss", "Tech Review", "desc",
                "http://tech.test", "http://tech.test/icon.png", ["tech", "science"], "en", 1000, 5),
        ]);
}

/// <summary>
/// Test sign-in: a request carrying <c>X-Test-User: &lt;user id&gt;</c> is authenticated as that user.
/// Requests without the header go through the real OpenIddict token validation.
/// </summary>
public class TestUserHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string Scheme = "TestUser";
    public const string Header = "X-Test-User";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(Header, out var id))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim("sub", id.ToString())], Scheme);
        return Task.FromResult(AuthenticateResult.Success(
            new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme)));
    }
}

public class ApiFactory : WebApplicationFactory<Program>
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"rssfeed-test-{Guid.NewGuid():N}.db");
    private readonly string _keysPath = Path.Combine(Path.GetTempPath(), $"rssfeed-keys-{Guid.NewGuid():N}");

    public FakeFeedFetcher Fetcher { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Default", $"Data Source={_dbPath};Pooling=False");
        builder.UseSetting("Auth:KeysPath", _keysPath);
        builder.UseSetting("Auth:DisableTransportSecurity", "true");
        builder.ConfigureServices(services =>
        {
            // Default scheme: test header when present, otherwise real OpenIddict validation.
            services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, TestUserHandler>(TestUserHandler.Scheme, null)
                .AddPolicyScheme("Combined", null, o => o.ForwardDefaultSelector = ctx =>
                    ctx.Request.Headers.ContainsKey(TestUserHandler.Header)
                        ? TestUserHandler.Scheme
                        : OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme);
            services.Configure<AuthenticationOptions>(o =>
            {
                o.DefaultScheme = "Combined";
                o.DefaultAuthenticateScheme = "Combined";
                o.DefaultChallengeScheme = "Combined";
            });

            services.RemoveAll<IFeedFetcher>();
            services.AddSingleton<IFeedFetcher>(Fetcher);
            services.RemoveAll<IFeedSearchProvider>();
            services.AddSingleton<IFeedSearchProvider, FakeSearchProvider>();
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try
        {
            Directory.Delete(_keysPath, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort cleanup of the temp keys.
        }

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
