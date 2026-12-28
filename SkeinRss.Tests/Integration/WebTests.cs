using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Data;

namespace SkeinRss.Tests.Integration;

/// <summary>The sign-in pages are static server-rendered forms. These tests post them the way a browser does.</summary>
[TestFixture]
public partial class WebTests
{
    private AppFactory _factory = null!;

    [SetUp]
    public void SetUp() => _factory = new AppFactory();

    [TearDown]
    public void TearDown() => _factory.Dispose();

    private static HttpClient Browser(AppFactory factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });

    /// <summary>Where a redirect leads, as a path on the test server. Fails the test if it leaves the site.</summary>
    private static string Target(HttpResponseMessage response)
    {
        var target = new Uri(new Uri("http://localhost"), response.Headers.Location!);
        target.Host.Should().Be("localhost", "redirects must stay on this site");
        return target.PathAndQuery;
    }

    [GeneratedRegex("<input[^>]*type=\"hidden\"[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenInput();

    [GeneratedRegex("(name|value)=\"([^\"]*)\"", RegexOptions.IgnoreCase)]
    private static partial Regex Attribute();

    /// <summary>Loads a page and returns the hidden fields of its form (antiforgery token, form handler).</summary>
    private static async Task<Dictionary<string, string>> HiddenFieldsAsync(HttpClient browser, string path)
    {
        var html = await browser.GetStringAsync(path);
        var fields = new Dictionary<string, string>();
        foreach (Match input in HiddenInput().Matches(html))
        {
            var attrs = Attribute().Matches(input.Value).ToDictionary(m => m.Groups[1].Value.ToLowerInvariant(), m => WebUtility.HtmlDecode(m.Groups[2].Value));
            if (attrs.TryGetValue("name", out var name))
            {
                fields[name] = attrs.GetValueOrDefault("value", "");
            }
        }

        return fields;
    }

    private static async Task<HttpResponseMessage> PostFormAsync(
        HttpClient browser, string path, Dictionary<string, string> hidden, Dictionary<string, string> fields)
    {
        var form = new Dictionary<string, string>(hidden);
        foreach (var field in fields)
        {
            form[field.Key] = field.Value;
        }

        return await browser.PostAsync(path, new FormUrlEncodedContent(form));
    }

    private static Task<HttpResponseMessage> LoginAsync(HttpClient browser, string email, string password, string path = "/account/login") =>
        HiddenFieldsAsync(browser, path).ContinueWith(t => PostFormAsync(browser, path, t.Result, new()
        {
            ["Input.Email"] = email,
            ["Input.Password"] = password,
        })).Unwrap();

    [Test]
    public async Task Dev_sign_in_opens_the_reader_as_the_configured_account_without_a_login()
    {
        using var factory = new AppFactory(devSignInEmail: "dev@example.test");
        await factory.CreateUserAsync("dev@example.test");
        var browser = Browser(factory);

        var response = await browser.GetAsync("/");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("Input.Password", "the reader opens instead of the sign-in form");
        response.Headers.TryGetValues("Set-Cookie", out var cookies).Should().BeTrue("the sign-in is kept for the circuit and later requests");
        cookies!.Should().Contain(c => c.StartsWith(".AspNetCore.Identity.Application"));
    }

    [Test]
    public async Task Dev_sign_in_does_nothing_for_an_unknown_email()
    {
        using var factory = new AppFactory(devSignInEmail: "nobody@example.test");
        await factory.CreateUserAsync("dev@example.test");

        var response = await Browser(factory).GetAsync("/");

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        Target(response).Should().StartWith("/account/login");
    }

    [Test]
    public async Task Dev_sign_in_is_ignored_outside_development()
    {
        using var factory = new AppFactory(devSignInEmail: "dev@example.test", environment: "Production");
        await factory.CreateUserAsync("dev@example.test");

        var response = await Browser(factory).GetAsync("/");

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        Target(response).Should().StartWith("/account/login");
    }

    [Test]
    public async Task Health_endpoint_is_anonymous()
    {
        var response = await Browser(_factory).GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Test]
    public async Task Anonymous_visitors_are_sent_to_the_sign_in_page_and_back()
    {
        var browser = Browser(_factory);

        var response = await browser.GetAsync("/sources");

        response.StatusCode.Should().Be(HttpStatusCode.Redirect);
        Target(response).Should().StartWith("/account/login").And.ContainEquivalentOf("ReturnUrl=%2Fsources");
    }

    [Test]
    public async Task Sign_in_page_is_plain_server_rendered_html_with_a_form()
    {
        var response = await Browser(_factory).GetAsync("/account/login");
        var html = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        html.Should().Contain("name=\"Input.Email\"").And.Contain("name=\"Input.Password\"").And.Contain("__RequestVerificationToken");
        // Static rendering: no interactive circuit is started for this page.
        html.Should().NotContain("blazor-interactive").And.NotContain("Blazor:{");
    }

    [Test]
    public async Task Signing_in_sets_the_cookie_and_opens_the_app()
    {
        await _factory.CreateUserAsync("me@example.test");
        var browser = Browser(_factory);

        var login = await LoginAsync(browser, "me@example.test", AppFactory.Password);

        login.StatusCode.Should().Be(HttpStatusCode.Redirect);
        Target(login).Should().Be("/");
        login.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith(".AspNetCore.Identity.Application="));

        var home = await browser.GetAsync("/");
        home.StatusCode.Should().Be(HttpStatusCode.OK);
        (await home.Content.ReadAsStringAsync()).Should().Contain("blazor.web");
    }

    [Test]
    public async Task Signing_in_returns_to_the_requested_page()
    {
        await _factory.CreateUserAsync("me@example.test");
        var browser = Browser(_factory);

        var login = await LoginAsync(browser, "me@example.test", AppFactory.Password, "/account/login?ReturnUrl=%2Fsources");

        Target(login).Should().Be("/sources");
    }

    [TestCase("https://evil.example/")]
    [TestCase("//evil.example/")]
    [TestCase("/\\evil.example/")]
    public async Task Sign_in_ignores_return_addresses_outside_this_site(string returnUrl)
    {
        await _factory.CreateUserAsync("me@example.test");
        var browser = Browser(_factory);

        var login = await LoginAsync(browser, "me@example.test", AppFactory.Password, $"/account/login?ReturnUrl={Uri.EscapeDataString(returnUrl)}");

        Target(login).Should().Be("/");
    }

    [Test]
    public async Task Wrong_password_does_not_sign_in()
    {
        await _factory.CreateUserAsync("wrong@example.test");
        var browser = Browser(_factory);

        var login = await LoginAsync(browser, "wrong@example.test", "not-the-password");

        login.StatusCode.Should().Be(HttpStatusCode.OK);
        (await login.Content.ReadAsStringAsync()).Should().Contain("Wrong email or password");
        login.Headers.TryGetValues("Set-Cookie", out var cookies);
        (cookies ?? []).Should().NotContain(c => c.StartsWith(".AspNetCore.Identity.Application="));
    }

    [Test]
    public async Task A_failed_sign_in_is_logged_with_the_address_and_the_reason()
    {
        await _factory.CreateUserAsync("logged@example.test");
        var browser = Browser(_factory);

        await LoginAsync(browser, "logged@example.test", "not-the-password");
        await LoginAsync(browser, "ghost@example.test", "whatever1!");

        _factory.Logs.Lines.Should().Contain(l => l.StartsWith("Failed sign-in from ") && l.EndsWith("for logged@example.test: wrong password"));
        _factory.Logs.Lines.Should().Contain(l => l.StartsWith("Failed sign-in from ") && l.EndsWith("for ghost@example.test: unknown account"));
        _factory.Logs.Lines.Should().NotContain(l => l.Contains("not-the-password"));
    }

    [Test]
    public async Task An_unknown_account_gets_the_same_message_as_a_wrong_password()
    {
        var login = await LoginAsync(Browser(_factory), "nobody@example.test", "whatever1!");

        (await login.Content.ReadAsStringAsync()).Should().Contain("Wrong email or password");
    }

    [Test]
    public async Task Five_wrong_passwords_lock_the_account()
    {
        await _factory.CreateUserAsync("lock@example.test");
        var browser = Browser(_factory);

        for (var i = 0; i < 5; i++)
        {
            await LoginAsync(browser, "lock@example.test", "not-the-password");
        }

        var locked = await LoginAsync(browser, "lock@example.test", AppFactory.Password);

        (await locked.Content.ReadAsStringAsync()).Should().Contain("temporarily locked");
    }

    [Test]
    public async Task Posting_the_sign_in_form_without_an_antiforgery_token_is_rejected()
    {
        var browser = Browser(_factory);
        var hidden = await HiddenFieldsAsync(browser, "/account/login");
        hidden.Remove("__RequestVerificationToken");

        var login = await PostFormAsync(browser, "/account/login", hidden, new()
        {
            ["Input.Email"] = "x@example.test",
            ["Input.Password"] = AppFactory.Password,
        });

        login.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Test]
    public async Task Registration_creates_an_account_and_signs_in()
    {
        var browser = Browser(_factory);
        var hidden = await HiddenFieldsAsync(browser, "/account/register");

        var register = await PostFormAsync(browser, "/account/register", hidden, new()
        {
            ["Input.Email"] = "new@example.test",
            ["Input.Password"] = AppFactory.Password,
        });

        register.StatusCode.Should().Be(HttpStatusCode.Redirect);
        register.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith(".AspNetCore.Identity.Application="));
        using var scope = _factory.Services.CreateScope();
        (await scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>().FindByEmailAsync("new@example.test"))
            .Should().NotBeNull();
    }

    [Test]
    public async Task Registration_rejects_a_weak_password_and_says_why()
    {
        var browser = Browser(_factory);
        var hidden = await HiddenFieldsAsync(browser, "/account/register");

        var register = await PostFormAsync(browser, "/account/register", hidden, new()
        {
            ["Input.Email"] = "weak@example.test",
            ["Input.Password"] = "abc",
        });

        register.StatusCode.Should().Be(HttpStatusCode.OK);
        (await register.Content.ReadAsStringAsync()).Should().Contain("at least");
    }

    [Test]
    public async Task Registration_can_be_turned_off()
    {
        using var closed = new AppFactory(allowRegistration: false);
        var browser = Browser(closed);

        var page = await browser.GetAsync("/account/register");
        var login = await browser.GetStringAsync("/account/login");

        page.StatusCode.Should().Be(HttpStatusCode.OK);
        var html = await page.Content.ReadAsStringAsync();
        html.Should().Contain("turned off").And.NotContain("Input.Password");
        login.Should().NotContain("Create one");
    }

    [Test]
    public async Task Signing_out_from_the_app_ends_the_session()
    {
        await _factory.CreateUserAsync("me@example.test");
        var browser = Browser(_factory);
        await LoginAsync(browser, "me@example.test", AppFactory.Password);

        var request = new HttpRequestMessage(HttpMethod.Get, "/account/logout");
        request.Headers.Add("Sec-Fetch-Site", "same-origin");
        var logout = await browser.SendAsync(request);

        logout.StatusCode.Should().Be(HttpStatusCode.Redirect);
        Target(logout).Should().Be("/account/login");
        (await browser.GetAsync("/sources")).StatusCode.Should().Be(HttpStatusCode.Redirect);
    }

    [Test]
    public async Task A_sign_out_link_followed_from_another_site_asks_first()
    {
        await _factory.CreateUserAsync("me@example.test");
        var browser = Browser(_factory);
        await LoginAsync(browser, "me@example.test", AppFactory.Password);

        var request = new HttpRequestMessage(HttpMethod.Get, "/account/logout");
        request.Headers.Add("Sec-Fetch-Site", "cross-site");
        var page = await browser.SendAsync(request);

        page.StatusCode.Should().Be(HttpStatusCode.OK);
        (await page.Content.ReadAsStringAsync()).Should().Contain("__RequestVerificationToken");
        (await browser.GetAsync("/sources")).StatusCode.Should().Be(HttpStatusCode.OK, "still signed in");

        var hidden = await HiddenFieldsAsync(browser, "/account/logout");
        var confirmed = await PostFormAsync(browser, "/account/logout", hidden, []);
        confirmed.StatusCode.Should().Be(HttpStatusCode.Redirect);
        (await browser.GetAsync("/sources")).StatusCode.Should().Be(HttpStatusCode.Redirect);
    }

    [TestCase("/swagger")]
    [TestCase("/swagger/v1/swagger.json")]
    [TestCase("/v1/updates")]
    [TestCase("/v1/subscriptions")]
    [TestCase("/v1/feeds/search?query=x")]
    [TestCase("/connect/authorize")]
    [TestCase("/connect/token")]
    [TestCase("/.well-known/openid-configuration")]
    public async Task The_old_api_and_sign_in_server_endpoints_are_gone(string path)
    {
        var response = await Browser(_factory).GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task Grpc_calls_are_not_served()
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/rssfeed.v1.Feeds/GetUpdates")
        {
            Content = new ByteArrayContent([0, 0, 0, 0, 0]) { Headers = { ContentType = new("application/grpc") } },
            Version = HttpVersion.Version20,
        };

        var response = await Browser(_factory).SendAsync(request);

        response.IsSuccessStatusCode.Should().BeFalse();
        response.Headers.Contains("grpc-status").Should().BeFalse();
    }
}
