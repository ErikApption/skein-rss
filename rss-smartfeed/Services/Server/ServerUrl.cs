namespace RssSmartfeed.Services.Server;

public static class ServerUrl
{
    /// <summary>
    /// Accepts "host", "host:port" or a full URL and returns "scheme://host[:port]/".
    /// Returns null when the text is not a usable address.
    /// </summary>
    public static string? Normalize(string? input)
    {
        input = input?.Trim();
        if (string.IsNullOrEmpty(input))
        {
            return null;
        }

        if (!input.Contains("://", StringComparison.Ordinal))
        {
            input = (IsLocalHost(input) ? "http://" : "https://") + input;
        }

        if (!Uri.TryCreate(input, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            || string.IsNullOrEmpty(uri.Host))
        {
            return null;
        }

        var builder = new UriBuilder(uri.Scheme, uri.Host, uri.IsDefaultPort ? -1 : uri.Port, uri.AbsolutePath.TrimEnd('/') + "/");
        return builder.Uri.AbsoluteUri;
    }

    private static bool IsLocalHost(string text)
    {
        var host = text.Split('/', 2)[0].Split(':', 2)[0];
        return host is "localhost" or "127.0.0.1" or "::1"
            || host.StartsWith("192.168.", StringComparison.Ordinal)
            || host.StartsWith("10.", StringComparison.Ordinal)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase);
    }
}

