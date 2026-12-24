namespace SkeinRss.Services.Feeds;

public static class FeedIcons
{
    /// <summary>
    /// The icon the feed declares. Many feeds declare none (Feedburner feeds, for one), so fall back to the
    /// site's favicon.ico, which nearly every site serves.
    /// </summary>
    public static string? Resolve(string? iconUrl, string? siteUrl)
    {
        if (!string.IsNullOrWhiteSpace(iconUrl))
        {
            return iconUrl;
        }
        return Uri.TryCreate(siteUrl, UriKind.Absolute, out var site) && site.Scheme is "http" or "https"
            ? new Uri(site, "/favicon.ico").AbsoluteUri
            : null;
    }
}