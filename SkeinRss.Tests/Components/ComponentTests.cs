using BlazorBlueprint.Components;
using Bunit;
using Bunit.TestDoubles;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Reader;

namespace SkeinRss.Tests.Components;

/// <summary>A bUnit context with the services the app's components need, backed by <see cref="FakeReader"/>.</summary>
public abstract class ComponentTests
{
    protected BunitContext Ctx { get; private set; } = null!;

    protected FakeReader Reader { get; private set; } = null!;
    protected ManualTime Time { get; private set; } = null!;

    /// <summary>Signed in as reader@example.test. Call <c>SetNotAuthorized()</c> to sign out.</summary>
    protected BunitAuthorizationContext Auth { get; private set; } = null!;

    protected NavigationManager Nav => Ctx.Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// Types into a Blazor Blueprint input and waits until the page shows the text. The input reports typing
    /// from JavaScript, so the test calls the same method the script would.
    /// </summary>
    protected static void Type(IRenderedComponent<IComponent> cut, string selector, string text)
    {
        var input = cut.FindComponents<BbInput>().First(c => c.FindAll(selector).Count > 0);
        // Not awaited: the script does not wait for the page to finish handling the text either.
        _ = cut.InvokeAsync(() => input.Instance.JsOnInput(text));
        cut.WaitForAssertion(() => (cut.Find(selector).GetAttribute("value") ?? "").Should().Be(text));
    }
    [SetUp]
    public void CreateContext()
    {
        Ctx = new BunitContext();
        Reader = new FakeReader();
        Ctx.Services.AddSingleton<IReaderService>(Reader);
        Ctx.Services.AddScoped<CurrentUser>();
        Time = new ManualTime(Make.Published.AddHours(1));
        Ctx.Services.AddSingleton<TimeProvider>(Time);
        // Existing tests exercise the mark-as-read controls; the default (hidden) is covered by its own tests.
        Ctx.Services.Configure<SkeinRss.Options.ReaderOptions>(o => o.TrackReadArticles = true);
        Ctx.Services.AddBlazorBlueprintComponents();
        Auth = Ctx.AddAuthorization();
        Auth.SetAuthorized("reader@example.test");
        Ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [TearDown]
    public void DisposeContext() => Ctx.Dispose();
}
