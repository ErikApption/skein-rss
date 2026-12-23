using System.Net;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using OpenIddict.Validation.AspNetCore;
using ShadCn.Blazor.Components;
using SkeinRss.Auth;
using SkeinRss.Components;
using SkeinRss.Data;
using SkeinRss.GrpcServices;
using SkeinRss.Options;
using SkeinRss.Reader;
using SkeinRss.Services.Feeds;
using SkeinRss.Services.Search;
using SkeinRss.Services.Stories;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// --- Options -------------------------------------------------------------------------------
builder.Services.Configure<FeedsOptions>(config.GetSection(FeedsOptions.SectionName));
builder.Services.Configure<StoriesOptions>(config.GetSection(StoriesOptions.SectionName));
builder.Services.Configure<AuthOptions>(config.GetSection(AuthOptions.SectionName));
var auth = config.GetSection(AuthOptions.SectionName).Get<AuthOptions>() ?? new AuthOptions();
builder.Services.Configure<RouteOptions>(o => o.LowercaseUrls = true);

// --- Database ------------------------------------------------------------------------------
var connectionString = config.GetConnectionString("Default") ?? "Data Source=rssfeed.db";
builder.Services.AddDbContext<AppDbContext>(o =>
{
    o.UseSqlite(connectionString);
    o.UseOpenIddict();
});

// --- Authentication: this server is an OpenID Connect provider (OpenIddict) ------------------
builder.Services
    .AddIdentity<AppUser, IdentityRole>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = auth.MinPasswordLength;
        o.Lockout.MaxFailedAccessAttempts = 5;
        // Use the OpenID Connect claim names so the sign-in cookie and the tokens agree.
        o.ClaimsIdentity.UserNameClaimType = OpenIddict.Abstractions.OpenIddictConstants.Claims.Name;
        o.ClaimsIdentity.UserIdClaimType = OpenIddict.Abstractions.OpenIddictConstants.Claims.Subject;
        o.ClaimsIdentity.RoleClaimType = OpenIddict.Abstractions.OpenIddictConstants.Claims.Role;
        o.ClaimsIdentity.EmailClaimType = OpenIddict.Abstractions.OpenIddictConstants.Claims.Email;
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(o =>
{
    o.LoginPath = "/account/login";
    o.Cookie.SameSite = SameSiteMode.Lax;
});

// API calls (gRPC, REST, Swagger) are authenticated with OpenIddict access tokens. The web UI uses the Identity
// cookie. This policy scheme picks one per request, so unauthenticated API calls still get 401, not a redirect.
const string RequestScheme = "AccessTokenOrCookie";
builder.Services.Configure<AuthenticationOptions>(o =>
{
    o.DefaultScheme = RequestScheme;
    o.DefaultAuthenticateScheme = RequestScheme;
    o.DefaultChallengeScheme = RequestScheme;
});
builder.Services.AddAuthentication().AddPolicyScheme(RequestScheme, "Access token or cookie", o =>
{
    o.ForwardDefaultSelector = context => IsApiRequest(context.Request)
        ? OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme
        : IdentityConstants.ApplicationScheme;
});

var signingCertificate = SigningCertificateStore.LoadOrCreate(auth.KeysPath, auth.KeyPassword);
builder.Services.AddOpenIddict()
    .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<AppDbContext>())
    .AddServer(o =>
    {
        o.SetAuthorizationEndpointUris("connect/authorize")
            .SetTokenEndpointUris("connect/token")
            .SetEndSessionEndpointUris("connect/logout")
            .SetUserInfoEndpointUris("connect/userinfo");

        o.AllowAuthorizationCodeFlow().AllowRefreshTokenFlow();
        o.RequireProofKeyForCodeExchange();
        o.RegisterScopes(
            OpenIddict.Abstractions.OpenIddictConstants.Scopes.OpenId,
            OpenIddict.Abstractions.OpenIddictConstants.Scopes.Profile,
            OpenIddict.Abstractions.OpenIddictConstants.Scopes.Email,
            OpenIddict.Abstractions.OpenIddictConstants.Scopes.OfflineAccess,
            ClientSeeder.ApiScope);

        o.SetAccessTokenLifetime(TimeSpan.FromMinutes(auth.AccessTokenMinutes));
        o.SetRefreshTokenLifetime(TimeSpan.FromDays(auth.RefreshTokenDays));
        o.AddSigningCertificate(signingCertificate).AddEncryptionCertificate(signingCertificate);

        if (!string.IsNullOrWhiteSpace(auth.Issuer))
        {
            o.SetIssuer(new Uri(auth.Issuer));
        }

        var aspNet = o.UseAspNetCore()
            .EnableAuthorizationEndpointPassthrough()
            .EnableEndSessionEndpointPassthrough()
            .EnableTokenEndpointPassthrough()
            .EnableUserInfoEndpointPassthrough()
            .EnableStatusCodePagesIntegration();
        if (auth.DisableTransportSecurity)
        {
            aspNet.DisableTransportSecurityRequirement();
        }
    })
    .AddValidation(o =>
    {
        o.UseLocalServer();
        o.UseAspNetCore();
    });

builder.Services.AddHostedService<ClientSeeder>();
builder.Services.AddAuthorization();
builder.Services.AddAntiforgery();
// Tokens are protected with the data protection keys. Persist them so tokens survive a restart.
var keysPath = config["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(keysPath))
{
    builder.Services.AddDataProtection()
        .SetApplicationName("SkeinRss")
        .PersistKeysToFileSystem(new DirectoryInfo(keysPath));
}

// --- CORS (needed by the WASM client when it is hosted on another origin) ---------------------
var origins = config.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(o => o.AddDefaultPolicy(p =>
{
    if (origins.Length > 0)
    {
        p.WithOrigins(origins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .WithExposedHeaders("Grpc-Status", "Grpc-Message", "Grpc-Encoding", "Grpc-Accept-Encoding");
    }
}));

// --- gRPC, JSON transcoding, Swagger --------------------------------------------------------
builder.Services
    .AddGrpc(o =>
    {
        o.ResponseCompressionAlgorithm = "gzip";
        o.ResponseCompressionLevel = System.IO.Compression.CompressionLevel.Fastest;
    })
    .AddJsonTranscoding();
builder.Services.AddGrpcSwagger();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo { Title = "Skein RSS API", Version = "v1" });
    c.AddSecurityDefinition("oidc", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.OAuth2,
        Flows = new OpenApiOAuthFlows
        {
            AuthorizationCode = new OpenApiOAuthFlow
            {
                AuthorizationUrl = new Uri("/connect/authorize", UriKind.Relative),
                TokenUrl = new Uri("/connect/token", UriKind.Relative),
                Scopes = new Dictionary<string, string> { ["api"] = "Access the Skein RSS API", ["openid"] = "Sign in" },
            },
        },
    });
    c.AddSecurityRequirement(document => new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference("oidc", document)] = ["api"],
    });
});
// Brotli and gzip for REST/JSON. gRPC responses use their own gzip message compression.
builder.Services.AddResponseCompression(o =>
{
    o.EnableForHttps = true;
    o.Providers.Add<BrotliCompressionProvider>();
    o.Providers.Add<GzipCompressionProvider>();
});

// --- Feed services --------------------------------------------------------------------------
builder.Services.AddMemoryCache();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ISummaryProcessor, SummaryProcessor>();
builder.Services.AddSingleton<IFeedCategorizer, FeedCategorizer>();
builder.Services.AddSingleton<IStoryClusterer, StoryClusterer>();
builder.Services.AddSingleton<IFeedRefreshService, FeedRefreshService>();
builder.Services.AddScoped<IUpdatesService, UpdatesService>();
builder.Services.AddScoped<ISubscriptionManager, SubscriptionManager>();

// --- Web UI: Blazor (interactive server) with ShadCn.Blazor components ------------------------
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddShadCnBlazorComponents();
builder.Services.AddReader();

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

// --- Pipeline -------------------------------------------------------------------------------
var app = builder.Build();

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

app.UseResponseCompression();

if (app.Environment.IsDevelopment() || config.GetValue("Swagger:Enabled", false))
{
    app.UseSwagger();
    app.UseSwaggerUI(o =>
    {
        o.OAuthClientId("skein-rss-swagger");
        o.OAuthUsePkce();
        o.OAuthScopes("openid", "api");
    });
}

app.UseRouting();
app.UseCors();
app.UseGrpcWeb(new GrpcWebOptions { DefaultEnabled = true });
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapStaticAssets();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapConnectEndpoints();
app.MapAccountPages();
app.MapGrpcService<FeedSearchService>();
app.MapGrpcService<SubscriptionsService>();
app.MapGrpcService<FeedsService>();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

await app.RunAsync();

static bool IsApiRequest(HttpRequest request) =>
    request.Headers.ContainsKey("Authorization")
    || request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) == true
    || request.Path.StartsWithSegments("/v1");

/// <summary>Entry point marker so integration tests can use WebApplicationFactory.</summary>
public partial class Program;
