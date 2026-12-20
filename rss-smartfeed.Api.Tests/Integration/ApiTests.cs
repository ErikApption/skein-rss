using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using RssSmartfeed.Api.Data;
using System.Net.Http.Json;
using System.Text.Json;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Net.Client;
using RssSmartfeed.Api.Grpc;
using RssSmartfeed.Api.Services.Feeds;

namespace RssSmartfeed.Api.Tests.Integration;

[TestFixture]
public class ApiTests
{
    private ApiFactory _factory = null!;
    private int _users;

    [SetUp]
    public void SetUp() => _factory = new ApiFactory();

    [TearDown]
    public void TearDown() => _factory.Dispose();

    private sealed class ResponseVersionHandler : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var response = await base.SendAsync(request, ct);
            response.Version = request.Version;
            return response;
        }
    }

    private const string Password = "Passw0rd!x";

    /// <summary>Creates a user and returns its id. The id is the test "token" accepted by <see cref="TestUserHandler"/>.</summary>
    private async Task<string> CreateUserAsync(string? email = null)
    {
        email ??= $"user{Interlocked.Increment(ref _users)}@example.test";
        using var scope = _factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        var user = new AppUser { UserName = email, Email = email };
        (await users.CreateAsync(user, Password)).Succeeded.Should().BeTrue();
        return user.Id;
    }

    private Task<string> SignInAsync() => CreateUserAsync();
    private GrpcChannel Channel() =>
        GrpcChannel.ForAddress(_factory.Server.BaseAddress, new GrpcChannelOptions
        {
            HttpHandler = new ResponseVersionHandler { InnerHandler = _factory.Server.CreateHandler() },
        });

    private static Metadata Auth(string token) => new() { { TestUserHandler.Header, token } };

    private static ParsedFeed Feed(string title, params (string Guid, string Title, string Summary, int MinutesAgo, string? Image)[] items) =>
        new(title, "http://site.test", null,
            items.Select(i => new ParsedItem(i.Guid, i.Title, $"http://site.test/{i.Guid}", i.Summary, false, null, i.Image,
                DateTime.UtcNow.AddMinutes(-i.MinutesAgo))).ToList());

    [Test]
    public async Task Health_endpoint_is_anonymous()
    {
        using var http = _factory.CreateClient();
        var response = await http.GetAsync("/health");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Test]
    public async Task Grpc_without_token_is_rejected()
    {
        using var channel = Channel();
        var client = new Feeds.FeedsClient(channel);

        var act = async () => await client.GetUpdatesAsync(new GetUpdatesRequest());

        (await act.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.Unauthenticated);
    }

    [Test]
    public async Task Rest_without_token_is_401()
    {
        using var http = _factory.CreateClient();
        (await http.GetAsync("/v1/updates")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task Search_returns_feed_results_with_topics()
    {
        var token = await SignInAsync();
        using var channel = Channel();

        var result = await new FeedSearch.FeedSearchClient(channel)
            .SearchAsync(new SearchRequest { Query = "tech" }, Auth(token));

        var hit = result.Results.Single();
        hit.FeedUrl.Should().Be("http://tech.test/rss");
        hit.Topics.Should().Contain("tech");
    }

    [Test]
    public async Task Search_requires_a_query()
    {
        var token = await SignInAsync();
        using var channel = Channel();

        var act = async () => await new FeedSearch.FeedSearchClient(channel).SearchAsync(new SearchRequest(), Auth(token));

        (await act.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.InvalidArgument);
    }

    [Test]
    public async Task Subscribe_autocategorizes_and_is_idempotent()
    {
        _factory.Fetcher.Set("http://tech.test/rss", Feed("Tech Review"));
        var token = await SignInAsync();
        using var channel = Channel();
        var client = new Subscriptions.SubscriptionsClient(channel);

        var first = await client.AddAsync(new AddSubscriptionRequest { Url = "http://tech.test/rss", Topics = { "tech" } }, Auth(token));
        var second = await client.AddAsync(new AddSubscriptionRequest { Url = "http://tech.test/rss" }, Auth(token));

        first.CategoryName.Should().Be("Technology");
        first.CategoryIsAuto.Should().BeTrue();
        second.SubscriptionId.Should().Be(first.SubscriptionId);
        (await client.ListAsync(new Empty(), Auth(token))).Subscriptions.Should().ContainSingle();
    }

    [Test]
    public async Task Manual_category_overrides_the_auto_category()
    {
        _factory.Fetcher.Set("http://tech.test/rss", Feed("Tech Review"));
        var token = await SignInAsync();
        using var channel = Channel();
        var client = new Subscriptions.SubscriptionsClient(channel);
        var sub = await client.AddAsync(new AddSubscriptionRequest { Url = "http://tech.test/rss", Topics = { "tech" } }, Auth(token));

        var moved = await client.SetCategoryAsync(
            new SetCategoryRequest { SubscriptionId = sub.SubscriptionId, CategoryName = "Work" }, Auth(token));

        moved.CategoryName.Should().Be("Work");
        moved.CategoryIsAuto.Should().BeFalse();
    }

    [Test]
    public async Task Adding_an_address_without_a_feed_is_not_found()
    {
        var token = await SignInAsync();
        using var channel = Channel();

        var act = async () => await new Subscriptions.SubscriptionsClient(channel)
            .AddAsync(new AddSubscriptionRequest { Url = "http://nothing.test/" }, Auth(token));

        (await act.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.NotFound);
    }

    [Test]
    public async Task Adding_a_non_http_url_is_invalid()
    {
        var token = await SignInAsync();
        using var channel = Channel();

        var act = async () => await new Subscriptions.SubscriptionsClient(channel)
            .AddAsync(new AddSubscriptionRequest { Url = "file:///etc/passwd" }, Auth(token));

        (await act.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.InvalidArgument);
    }

    [Test]
    public async Task GetUpdates_refreshes_once_then_serves_the_cache_and_groups_similar_items_into_a_story()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed("Outlet A",
            ("a1", "Central bank raises interest rates to 5 percent", "The central bank announced a rate increase citing inflation.", 60, null),
            ("a2", "Slow cooked tomato soup recipe", "Tomatoes, basil and garlic.", 50, null)));
        _factory.Fetcher.Set("http://b.test/rss", Feed("Outlet B",
            ("b1", "Interest rates raised by central bank amid inflation", "Inflation pushed the central bank to raise rates to 5 percent.", 30, "http://img.test/b1.jpg")));

        var token = await SignInAsync();
        using var channel = Channel();
        var subs = new Subscriptions.SubscriptionsClient(channel);
        await subs.AddAsync(new AddSubscriptionRequest { Url = "http://a.test/rss", Topics = { "news" } }, Auth(token));
        await subs.AddAsync(new AddSubscriptionRequest { Url = "http://b.test/rss", Topics = { "news" } }, Auth(token));
        var feeds = new Feeds.FeedsClient(channel);

        var first = await feeds.GetUpdatesAsync(new GetUpdatesRequest(), Auth(token));
        var fetchesAfterFirst = _factory.Fetcher.FetchCount;
        var second = await feeds.GetUpdatesAsync(new GetUpdatesRequest(), Auth(token));

        fetchesAfterFirst.Should().Be(2);
        _factory.Fetcher.FetchCount.Should().Be(2, "the second call must use the cache");
        second.Categories.Should().BeEquivalentTo(first.Categories);

        first.Feeds.Should().HaveCount(2);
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
        var token = await SignInAsync();
        using var channel = Channel();
        var subs = new Subscriptions.SubscriptionsClient(channel);
        await subs.AddAsync(new AddSubscriptionRequest { Url = "http://ok.test/rss" }, Auth(token));
        await subs.AddAsync(new AddSubscriptionRequest { Url = "http://bad.test/rss" }, Auth(token));
        _factory.Fetcher.Fail("http://bad.test/rss");

        var updates = await new Feeds.FeedsClient(channel).GetUpdatesAsync(new GetUpdatesRequest(), Auth(token));

        updates.Errors.Should().ContainSingle().Which.FeedUrl.Should().Be("http://bad.test/rss");
        updates.Categories.SelectMany(c => c.Stories).Should().ContainSingle();
    }

    [Test]
    public async Task Days_window_filters_items()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed("A",
            ("new", "Fresh news today", "x", 60, null),
            ("old", "Old news from three days ago", "y", 60 * 24 * 3, null)));
        var token = await SignInAsync();
        using var channel = Channel();
        await new Subscriptions.SubscriptionsClient(channel).AddAsync(new AddSubscriptionRequest { Url = "http://a.test/rss" }, Auth(token));
        var feeds = new Feeds.FeedsClient(channel);

        var oneDay = await feeds.GetUpdatesAsync(new GetUpdatesRequest { Days = 1 }, Auth(token));
        var week = await feeds.GetUpdatesAsync(new GetUpdatesRequest { Days = 7 }, Auth(token));

        oneDay.Categories.SelectMany(c => c.Stories).Should().ContainSingle();
        week.Categories.SelectMany(c => c.Stories).Should().HaveCount(2);
    }

    [Test]
    public async Task Users_cannot_see_or_remove_each_others_subscriptions()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed("A", ("a1", "Item", "x", 5, null)));
        var alice = await SignInAsync();
        var bob = await SignInAsync();
        using var channel = Channel();
        var subs = new Subscriptions.SubscriptionsClient(channel);
        var sub = await subs.AddAsync(new AddSubscriptionRequest { Url = "http://a.test/rss" }, Auth(alice));

        (await subs.ListAsync(new Empty(), Auth(bob))).Subscriptions.Should().BeEmpty();
        var act = async () => await subs.RemoveAsync(new RemoveSubscriptionRequest { SubscriptionId = sub.SubscriptionId }, Auth(bob));
        (await act.Should().ThrowAsync<RpcException>()).Which.StatusCode.Should().Be(StatusCode.NotFound);
        (await new Feeds.FeedsClient(channel).GetUpdatesAsync(new GetUpdatesRequest(), Auth(bob))).Categories.Should().BeEmpty();
    }

    [Test]
    public async Task Removing_a_subscription_removes_it_from_the_list()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed("A", ("a1", "Item", "x", 5, null)));
        var token = await SignInAsync();
        using var channel = Channel();
        var subs = new Subscriptions.SubscriptionsClient(channel);
        var sub = await subs.AddAsync(new AddSubscriptionRequest { Url = "http://a.test/rss" }, Auth(token));

        await subs.RemoveAsync(new RemoveSubscriptionRequest { SubscriptionId = sub.SubscriptionId }, Auth(token));

        (await subs.ListAsync(new Empty(), Auth(token))).Subscriptions.Should().BeEmpty();
    }

    [Test]
    public async Task Json_transcoding_serves_the_same_updates_over_rest()
    {
        _factory.Fetcher.Set("http://a.test/rss", Feed("A", ("a1", "Item", "x", 5, null)));
        var token = await SignInAsync();
        using var http = _factory.CreateClient();
        http.DefaultRequestHeaders.Add(TestUserHandler.Header, token);

        (await http.PostAsJsonAsync("/v1/subscriptions", new { url = "http://a.test/rss" })).EnsureSuccessStatusCode();
        var json = await http.GetFromJsonAsync<JsonElement>("/v1/updates?days=1");

        json.GetProperty("categories")[0].GetProperty("stories")[0].GetProperty("lead").GetProperty("title").GetString()
            .Should().Be("Item");
    }

    [Test]
    public async Task Swagger_document_lists_the_transcoded_routes()
    {
        using var http = _factory.CreateClient();

        var doc = await http.GetStringAsync("/swagger/v1/swagger.json");

        doc.Should().Contain("/v1/updates").And.Contain("/v1/subscriptions").And.Contain("/connect/authorize");
    }

    // --- OpenID Connect -------------------------------------------------------------------

    private const string DesktopClient = "rss-smartfeed-desktop";
    private const string DesktopRedirect = "http://localhost:52301/authentication-callback";

    private HttpClient BrowserLikeClient() =>
        _factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    private static (string Verifier, string Challenge) Pkce()
    {
        var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string AuthorizeUrl(string challenge, string clientId = DesktopClient, string redirect = DesktopRedirect) =>
        "/connect/authorize?response_type=code&state=xyz&code_challenge_method=S256"
        + $"&client_id={clientId}&redirect_uri={Uri.EscapeDataString(redirect)}"
        + $"&scope={Uri.EscapeDataString("openid profile email offline_access api")}&code_challenge={challenge}";

    private static async Task<string> SignInInBrowserAsync(HttpClient browser, string authorizeUrl, string email)
    {
        var toLogin = await browser.GetAsync(authorizeUrl);
        toLogin.StatusCode.Should().Be(HttpStatusCode.Redirect);
        toLogin.Headers.Location!.AbsolutePath.Should().Be("/account/login");

        var page = await browser.GetStringAsync(toLogin.Headers.Location.PathAndQuery);
        var antiforgery = WebUtility.HtmlDecode(Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);
        var returnUrl = System.Web.HttpUtility.ParseQueryString(toLogin.Headers.Location.Query)["ReturnUrl"]!;

        var login = await browser.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = antiforgery,
            ["email"] = email,
            ["password"] = Password,
            ["returnUrl"] = returnUrl,
        }));
        login.StatusCode.Should().Be(HttpStatusCode.Redirect);

        var callback = await browser.GetAsync(login.Headers.Location!.OriginalString);
        callback.StatusCode.Should().Be(HttpStatusCode.Redirect);
        callback.Headers.Location!.OriginalString.Should().StartWith(DesktopRedirect);
        var query = System.Web.HttpUtility.ParseQueryString(callback.Headers.Location.Query);
        query["state"].Should().Be("xyz");
        return query["code"]!;
    }

    [Test]
    public async Task Discovery_document_describes_the_oidc_endpoints()
    {
        using var http = _factory.CreateClient();

        var doc = await http.GetFromJsonAsync<JsonElement>("/.well-known/openid-configuration");

        doc.GetProperty("authorization_endpoint").GetString().Should().EndWith("/connect/authorize");
        doc.GetProperty("token_endpoint").GetString().Should().EndWith("/connect/token");
        doc.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(e => e.GetString()).Should().Contain("S256");
        (await http.GetAsync("/.well-known/jwks")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Test]
    public async Task Authorization_code_flow_with_pkce_issues_tokens_that_work_against_the_api()
    {
        await CreateUserAsync("flow@example.test");
        using var browser = BrowserLikeClient();
        var (verifier, challenge) = Pkce();

        var code = await SignInInBrowserAsync(browser, AuthorizeUrl(challenge), "flow@example.test");

        var tokenResponse = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = DesktopClient,
            ["code"] = code,
            ["redirect_uri"] = DesktopRedirect,
            ["code_verifier"] = verifier,
        }));
        tokenResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var tokens = await tokenResponse.Content.ReadFromJsonAsync<JsonElement>();
        tokens.GetProperty("id_token").GetString().Should().NotBeNullOrEmpty();
        var refreshToken = tokens.GetProperty("refresh_token").GetString()!;

        using var api = _factory.CreateClient();
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.GetProperty("access_token").GetString());
        (await api.GetAsync("/v1/subscriptions")).StatusCode.Should().Be(HttpStatusCode.OK);

        var refreshed = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = DesktopClient,
            ["refresh_token"] = refreshToken,
        }));
        refreshed.StatusCode.Should().Be(HttpStatusCode.OK);
        (await refreshed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("access_token").GetString().Should().NotBeNullOrEmpty();
    }

    [Test]
    public async Task Token_exchange_with_the_wrong_pkce_verifier_is_rejected()
    {
        await CreateUserAsync("pkce@example.test");
        using var browser = BrowserLikeClient();
        var (_, challenge) = Pkce();
        var code = await SignInInBrowserAsync(browser, AuthorizeUrl(challenge), "pkce@example.test");

        var response = await browser.PostAsync("/connect/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = DesktopClient,
            ["code"] = code,
            ["redirect_uri"] = DesktopRedirect,
            ["code_verifier"] = Pkce().Verifier,
        }));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Authorize_rejects_unregistered_redirect_uris_and_missing_pkce()
    {
        using var browser = BrowserLikeClient();

        var badRedirect = await browser.GetAsync(AuthorizeUrl(Pkce().Challenge, redirect: "http://evil.test/callback"));
        badRedirect.StatusCode.Should().Be(HttpStatusCode.BadRequest, "an unregistered redirect must never be followed");

        var noPkce = await browser.GetAsync(
            $"/connect/authorize?response_type=code&client_id={DesktopClient}&redirect_uri={Uri.EscapeDataString(DesktopRedirect)}&scope=openid");
        noPkce.Headers.Location?.OriginalString.Should().Contain("error=invalid_request");
    }

    [Test]
    public async Task Wrong_password_does_not_sign_in()
    {
        await CreateUserAsync("wrong@example.test");
        using var browser = BrowserLikeClient();
        var toLogin = await browser.GetAsync(AuthorizeUrl(Pkce().Challenge));
        var page = await browser.GetStringAsync(toLogin.Headers.Location!.PathAndQuery);
        var antiforgery = WebUtility.HtmlDecode(Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);

        var login = await browser.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = antiforgery,
            ["email"] = "wrong@example.test",
            ["password"] = "not-the-password",
            ["returnUrl"] = "/",
        }));

        login.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await login.Content.ReadAsStringAsync()).Should().Contain("Wrong email or password");
    }

    [Test]
    public async Task Registration_page_creates_an_account_and_signs_in()
    {
        using var browser = BrowserLikeClient();
        var page = await browser.GetStringAsync("/account/register");
        var antiforgery = WebUtility.HtmlDecode(Regex.Match(page, "name=\"__RequestVerificationToken\" value=\"([^\"]+)\"").Groups[1].Value);

        var register = await browser.PostAsync("/account/register", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = antiforgery,
            ["email"] = "new@example.test",
            ["password"] = Password,
            ["returnUrl"] = "/",
        }));

        register.StatusCode.Should().Be(HttpStatusCode.Redirect);
        using var scope = _factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByEmailAsync("new@example.test"))
            .Should().NotBeNull();
    }

    [Test]
    public async Task Login_post_without_antiforgery_token_is_rejected()
    {
        using var browser = BrowserLikeClient();

        var login = await browser.PostAsync("/account/login", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["email"] = "x@example.test",
            ["password"] = Password,
            ["returnUrl"] = "/",
        }));

        login.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }
}