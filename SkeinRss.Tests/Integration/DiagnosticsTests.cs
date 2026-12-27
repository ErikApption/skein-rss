using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Services.Feeds;
namespace SkeinRss.Tests.Integration;

/// <summary>The diagnostics download of cached items and their story grouping.</summary>
[TestFixture]
public partial class DiagnosticsTests
{
    private static ParsedFeed Feed(string title, params (string Guid, string Title, string Summary, string? Image)[] items) =>
        new(title, $"http://{title.Replace(" ", "").ToLowerInvariant()}.test", null,
            items.Select((i, n) => new ParsedItem(i.Guid, i.Title, $"http://site.test/{i.Guid}", i.Summary, false, "Ann", i.Image,
                DateTime.UtcNow.AddMinutes(-10 - n))).ToList());

    private static async Task<HttpClient> SignedInAsync(AppFactory factory)
    {
        var browser = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true });
        var html = await browser.GetStringAsync("/account/login");
        var form = HiddenInput().Matches(html)
            .Select(m => (Name: NameAttr().Match(m.Value).Groups[1].Value, Value: ValueAttr().Match(m.Value).Groups[1].Value))
            .Where(f => f.Name.Length > 0)
            .ToDictionary(f => f.Name, f => WebUtility.HtmlDecode(f.Value));
        form["Input.Email"] = "diag@example.test";
        form["Input.Password"] = AppFactory.Password;
        (await browser.PostAsync("/account/login", new FormUrlEncodedContent(form))).StatusCode.Should().Be(HttpStatusCode.Redirect);
        return browser;
    }

    private static async Task SeedAsync(AppFactory factory)
    {
        factory.Fetcher.Set("http://a.test/rss", Feed("Alpha News",
            ("a1", "Xbox outage explained by CTO Scott Van Vliet", "The Xbox CTO explained the server outage.", "http://img.test/a1.jpg"),
            ("a2", "Same text everywhere", "Copied summary", null)));
        factory.Fetcher.Set("http://b.test/rss", Feed("Beta Games",
            ("b1", "CTO Scott Van Vliet explains the Xbox outage", "Xbox CTO Scott Van Vliet explained the outage.", null),
            ("b2", "Same text everywhere", "Copied summary", null)));
        var user = await factory.CreateUserAsync("diag@example.test");
        using var scope = factory.Services.CreateScope();
        var subs = scope.ServiceProvider.GetRequiredService<ISubscriptionManager>();
        await subs.AddAsync(user, "http://a.test/rss", ["news"], null, default);
        await subs.AddAsync(user, "http://b.test/rss", ["games"], null, default);
        await scope.ServiceProvider.GetRequiredService<IUpdatesService>().GetAsync(user, 7, default);
    }

    [Test]
    public async Task The_download_is_not_there_unless_enabled()
    {
        using var factory = new AppFactory();
        await SeedAsync(factory);
        var browser = await SignedInAsync(factory);
        (await browser.GetAsync("/diagnostics/items.json")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Test]
    public async Task The_download_needs_a_signed_in_user()
    {
        using var factory = new AppFactory(diagnostics: true);
        var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var response = await anonymous.GetAsync("/diagnostics/items.json");
        response.StatusCode.Should().BeOneOf(HttpStatusCode.Redirect, HttpStatusCode.Unauthorized);
    }

    [Test]
    public async Task The_download_has_every_item_with_what_the_grouping_uses_and_its_result()
    {
        using var factory = new AppFactory(diagnostics: true);
        await SeedAsync(factory);
        var browser = await SignedInAsync(factory);
        var response = await browser.GetAsync("/diagnostics/items.json");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType!.MediaType.Should().Be("application/json");
        response.Content.Headers.ContentDisposition!.FileName.Should().StartWith("skein-items-").And.EndWith(".json");

        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        root.GetProperty("formatVersion").GetInt32().Should().Be(1);
        root.GetProperty("windowDays").GetInt32().Should().Be(7);
        var options = root.GetProperty("storyOptions");
        foreach (var name in new[] { "enabled", "similarityThreshold", "clusterWindowDays", "titleWeight", "categoryMode", "maxAlternates" })
        {
            options.TryGetProperty(name, out _).Should().BeTrue(name);
        }
        options.GetProperty("categoryMode").GetString().Should().Be("LeadItem");

        var feeds = root.GetProperty("feeds").EnumerateArray().ToList();
        feeds.Should().HaveCount(2);
        feeds[0].GetProperty("categoryName").GetString().Should().NotBeEmpty();

        var items = root.GetProperty("items").EnumerateArray().ToList();
        items.Should().HaveCount(4);
        foreach (var name in new[] { "id", "feedId", "subscriptionId", "categoryId", "groupKey", "guid", "title", "summary",
                     "summaryIsHtml", "link", "author", "imageUrl", "hasImage", "publishedUtc", "duplicateOfId", "storyId" })
        {
            items[0].TryGetProperty(name, out _).Should().BeTrue(name);
        }
        JsonElement Item(string guid) => items.Single(i => i.GetProperty("guid").GetString() == guid);
        Item("a1").GetProperty("hasImage").GetBoolean().Should().BeTrue();
        Item("a1").GetProperty("publishedUtc").GetString().Should().EndWith("Z");

        // The copies: one is dropped before grouping and points at the one kept.
        var copies = new[] { Item("a2"), Item("b2") };
        copies.Count(c => c.GetProperty("duplicateOfId").ValueKind == JsonValueKind.Null).Should().Be(1);
        var dropped = copies.Single(c => c.GetProperty("duplicateOfId").ValueKind != JsonValueKind.Null);
        dropped.GetProperty("storyId").ValueKind.Should().Be(JsonValueKind.Null);

        // The grouping: the two outage items are one story, and every kept item is in exactly one story.
        Item("a1").GetProperty("storyId").GetInt64().Should().Be(Item("b1").GetProperty("storyId").GetInt64());
        var stories = root.GetProperty("stories").EnumerateArray().ToList();
        var members = stories.SelectMany(s => s.GetProperty("alternateIds").EnumerateArray().Select(a => a.GetInt64())
            .Append(s.GetProperty("leadId").GetInt64())).ToList();
        members.Should().OnlyHaveUniqueItems().And.HaveCount(3);
    }

    [System.Text.RegularExpressions.GeneratedRegex("<input[^>]*type=\"hidden\"[^>]*>", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex HiddenInput();
    [System.Text.RegularExpressions.GeneratedRegex("name=\"([^\"]*)\"")]
    private static partial System.Text.RegularExpressions.Regex NameAttr();
    [System.Text.RegularExpressions.GeneratedRegex("value=\"([^\"]*)\"")]
    private static partial System.Text.RegularExpressions.Regex ValueAttr();
}
