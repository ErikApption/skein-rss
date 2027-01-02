using BlazorBlueprint.Components;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SkeinRss.Auth;
using SkeinRss.Components;
using SkeinRss.Data;
using SkeinRss.Options;
using SkeinRss.Reader;
using SkeinRss.Services.Diagnostics;
using SkeinRss.Services.Feeds;
using SkeinRss.Services.Search;
using SkeinRss.Services.Stories;
using System.Net;
using System.Security.Claims;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// --- Options -------------------------------------------------------------------------------
builder.Services.Configure<FeedsOptions>(config.GetSection(FeedsOptions.SectionName));
builder.Services.Configure<StoriesOptions>(config.GetSection(StoriesOptions.SectionName));
builder.Services.Configure<AuthOptions>(config.GetSection(AuthOptions.SectionName));
builder.Services.Configure<DiagnosticsOptions>(config.GetSection(DiagnosticsOptions.SectionName));
builder.Services.Configure<ReaderOptions>(config.GetSection(ReaderOptions.SectionName));
var auth = config.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();

// --- Database ------------------------------------------------------------------------------
var connectionString = config.GetConnectionString("Default") ?? "Data Source=rssfeed.db";
builder.Services.AddDbContext<AppDbContext>(o =>
{
    o.UseSqlite(connectionString);
    // The schema still contains the OpenIddict tables from the time this app was an OpenID Connect server.
    // Keeping the mapping keeps the model and the migrations in step. Dropping the tables needs a migration.
    o.UseOpenIddict();
});

// --- Sign-in: ASP.NET Core Identity with a cookie -------------------------------------------
builder.Services
    .AddIdentity<AppUser, IdentityRole>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = auth.MinPasswordLength;
        o.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/account/login";
    o.AccessDeniedPath = "/account/login";
    o.Cookie.SameSite = SameSiteMode.Lax;
    o.ExpireTimeSpan = TimeSpan.FromDays(14);
    o.SlidingExpiration = true;
});

builder.Services.AddAuthorization();

// Cookies and antiforgery tokens are protected with the data protection keys. Persist them so
// people stay signed in across restarts.
var keysPath = config["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(keysPath))
{
    builder.Services.AddDataProtection()
        .SetApplicationName("SkeinRss")
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath));
}

// --- Web UI: Blazor with mixed render modes -------------------------------------------------
// Sign-in pages are static server-side rendered. The reader runs on Interactive Server. See Components/App.razor.
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddBlazorBlueprintComponents();
builder.Services.AddReader();

// --- Feed services --------------------------------------------------------------------------
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ISummaryProcessor, SummaryProcessor>();
builder.Services.AddSingleton<IFeedCategorizer, FeedCategorizer>();
builder.Services.AddSingleton<ITermExtractor, LuceneTermExtractor>();
builder.Services.AddSingleton<IStoryClusterer, StoryClusterer>();
builder.Services.AddSingleton<IAccentColorService, AccentColorService>();
builder.Services.AddSingleton<IFeedUpdateNotifier, FeedUpdateNotifier>();
builder.Services.AddSingleton<IFeedRefreshService, FeedRefreshService>();
builder.Services.AddHostedService<FeedRefreshWorker>();
builder.Services.AddScoped<IUpdatesService, UpdatesService>();
builder.Services.AddScoped<ISubscriptionManager, SubscriptionManager>();
builder.Services.AddScoped<IItemsExporter, ItemsExporter>();

var feeds = config.GetSection(FeedsOptions.SectionName).Get<FeedsOptions>() ?? new FeedsOptions();
builder.Services
    .AddHttpClient<IFeedFetcher, FeedFetcher>(FeedFetcher.HttpClientName, c =>
    {
        c.DefaultRequestHeaders.UserAgent.ParseAdd("SkeinRss/1.0");
        c.Timeout = Timeout.InfiniteTimeSpan; // the fetcher enforces its own timeout
    })
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = feeds.MaxRedirects,
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectCallback = (context, ct) => NetworkGuard.ConnectAsync(context, ct, feeds.AllowPrivateNetworks),
    });

builder.Services.AddHttpClient<IFeedSearchProvider, FeedlySearchProvider>(FeedlySearchProvider.HttpClientName, c =>
{
    c.DefaultRequestHeaders.UserAgent.ParseAdd("SkeinRss/1.0");
    c.Timeout = TimeSpan.FromSeconds(10);
});

builder.Services.AddHttpClient<IRssHubMatcher, RssHubMatcher>(RssHubMatcher.HttpClientName, c =>
{
    c.DefaultRequestHeaders.UserAgent.ParseAdd("SkeinRss/1.0");
    c.Timeout = TimeSpan.FromSeconds(30); // the route patterns are about 1.5 MB
});

// --- Pipeline -------------------------------------------------------------------------------
var app = builder.Build();

if (auth.TrustForwardedHeaders)
{
    var forwarded = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor };
    // The proxy is not on loopback (in Docker it is another container), and the setting says it is the only way in.
    forwarded.KnownIPNetworks.Clear();
    forwarded.KnownProxies.Clear();
    app.UseForwardedHeaders(forwarded);
}

if (config.GetValue("Database:MigrateOnStartup", true))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    var dataSource = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(connectionString).DataSource;
    if (Path.GetDirectoryName(Path.GetFullPath(dataSource)) is { Length: > 0 } dir && dataSource != ":memory:")
    {
        Directory.CreateDirectory(dir);
    }

    db.Database.Migrate();
}

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
}

app.UseRouting();
app.UseAuthentication();
app.UseDevSignIn(auth);
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
// Diagnostics: the signed-in user's cached items and their story grouping as JSON. Only mapped when enabled.
if (config.GetValue<bool>($"{DiagnosticsOptions.SectionName}:{nameof(DiagnosticsOptions.Enabled)}"))
{
    app.MapGet("/diagnostics/items.json", async (HttpContext http, IItemsExporter exporter, TimeProvider time, int? days, CancellationToken ct) =>
    {
        var userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null)
        {
            return Results.Unauthorized();
        }
        var export = await exporter.ExportAsync(userId, days ?? 7, ct);
        http.Response.Headers.CacheControl = "no-store";
        var name = $"skein-items-{time.GetUtcNow():yyyyMMdd-HHmmss}.json";
        return Results.File(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(export, ItemsExporter.Json),
            "application/json",
            name);
    }).RequireAuthorization();
}
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();

/// <summary>Entry point marker so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
