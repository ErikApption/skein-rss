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

    /// <summary>Signed in as reader@example.test. Call <c>SetNotAuthorized()</c> to sign out.</summary>
    protected BunitAuthorizationContext Auth { get; private set; } = null!;

    protected NavigationManager Nav => Ctx.Services.GetRequiredService<NavigationManager>();

    /// <summary>
    /// Types into an input and waits until the page shows the text. A component handles an input event a
    /// moment after it is raised, so assertions made straight away could see the old state.
    /// </summary>
    protected static void Type<T>(IRenderedComponent<T> cut, string selector, string text)
        where T : IComponent
    {
        cut.Find(selector).Input(text);
        cut.WaitForAssertion(() => (cut.Find(selector).GetAttribute("value") ?? "").Should().Be(text));
    }

    [SetUp]
    public void CreateContext()
    {
        Ctx = new BunitContext();
        Reader = new FakeReader();
        Ctx.Services.AddSingleton<IReaderService>(Reader);
        Ctx.Services.AddScoped<CurrentUser>();
        Auth = Ctx.AddAuthorization();
        Auth.SetAuthorized("reader@example.test");
        Ctx.JSInterop.Mode = JSRuntimeMode.Loose;
    }

    [TearDown]
    public void DisposeContext() => Ctx.Dispose();
}
