using System.Text.Json;
using RssSmartfeed.Services.State;

namespace RssSmartfeed.Services.Server;

/// <summary>
/// Decides which API server the app talks to. Order of precedence:
/// 1. the address the user saved on the login page,
/// 2. in the browser, <c>/client-config.json</c> served by the web host (set from the container environment),
/// 3. the <c>RSSSMARTFEED_SERVER</c> environment variable (desktop),
/// 4. <see cref="DefaultUrl"/>.
/// </summary>
public static class ServerLocation
{
    public const string DefaultUrl = "http://localhost:8080/";
    private const string SettingsKey = "server-url";

    /// <summary>The address in use for this run. Set once at startup, before the host is built.</summary>
    public static string Current { get; private set; } = DefaultUrl;

    /// <summary>Where the address came from, for display on the login page.</summary>
    public static string Source { get; private set; } = "default";

    public static string? Saved => ServerUrl.Normalize(AppStorage.Read(SettingsKey));

    public static void Save(string url)
    {
        if (ServerUrl.Normalize(url) is { } normalized)
        {
            AppStorage.Write(SettingsKey, normalized);
        }
    }

    public static async Task InitializeAsync()
    {
        if (Saved is { } saved)
        {
            (Current, Source) = (saved, "saved");
        }
        else if (await TryReadHostedConfigAsync() is { } hosted)
        {
            (Current, Source) = (hosted, "web host");
        }
        else if (ServerUrl.Normalize(Environment.GetEnvironmentVariable("RSSSMARTFEED_SERVER")) is { } fromEnvironment)
        {
            (Current, Source) = (fromEnvironment, "environment");
        }
    }

    private static async Task<string?> TryReadHostedConfigAsync()
    {
        if (!OperatingSystem.IsBrowser() || BrowserOrigin() is not { } origin)
        {
            return null;
        }

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var stream = await http.GetStreamAsync(new Uri(new Uri(origin), "client-config.json"));
            using var doc = await JsonDocument.ParseAsync(stream);
            return doc.RootElement.TryGetProperty("apiBaseUrl", out var value) ? ServerUrl.Normalize(value.GetString()) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or UriFormatException)
        {
            return null;
        }
    }

    private static string? BrowserOrigin()
    {
#if __WASM__
        return Uno.Foundation.WebAssemblyRuntime.InvokeJS("window.location.origin");
#else
        return null;
#endif
    }
}
