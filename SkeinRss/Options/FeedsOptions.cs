namespace SkeinRss.Options;

public enum SummaryHtmlMode
{
    /// <summary>Convert summaries to plain text.</summary>
    Strip,
    /// <summary>Store and serve summaries as sanitized HTML.</summary>
    Keep,
}

public enum StoryCategoryMode
{
    /// <summary>Cluster across all feeds. A story is listed under its lead item's category.</summary>
    LeadItem,
    /// <summary>Cluster only items whose subscriptions share a category.</summary>
    WithinCategory,
}

public class StoriesOptions
{
    public const string SectionName = "Stories";

    public bool Enabled { get; set; } = true;
    /// <summary>
    /// How alike (cosine of the term vectors) an item must be to a story to join it. Outlets word the same news
    /// differently, so real headline pairs about one event mostly score 0.3 to 0.5. Lower values start to merge
    /// related but different stories.
    /// </summary>
    public double SimilarityThreshold { get; set; } = 0.3;
    /// <summary>
    /// How far apart in time the items of one story may be, in days. A story only takes an item published within this
    /// time of its earliest and latest item. The default is a whole week.
    /// </summary>
    public int ClusterWindowDays { get; set; } = 7;
    public double TitleWeight { get; set; } = 3;
    public StoryCategoryMode CategoryMode { get; set; } = StoryCategoryMode.LeadItem;
    public int MaxAlternates { get; set; } = 10;
}

public class FeedsOptions
{
    public const string SectionName = "Feeds";

    /// <summary>How long fetched feed content is considered fresh.</summary>
    public TimeSpan CacheTtl { get; set; } = TimeSpan.FromMinutes(15);
    /// <summary>
    /// How often the server checks all followed feeds for staleness and refreshes them, so open pages get new
    /// items live. Zero or negative turns background refresh off; feeds then refresh only when a page loads.
    /// </summary>
    public TimeSpan BackgroundRefreshInterval { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Items older than this are purged.</summary>
    public int RetentionDays { get; set; } = 30;

    public SummaryHtmlMode SummaryHtml { get; set; } = SummaryHtmlMode.Strip;
    public int SummaryMaxLength { get; set; } = 500;
    public int SummaryHtmlMaxLength { get; set; } = 2000;

    public int MaxConcurrentRefreshes { get; set; } = 8;
    public int MaxResponseBytes { get; set; } = 5 * 1024 * 1024;
    public int FetchTimeoutSeconds { get; set; } = 15;
    public int MaxRedirects { get; set; } = 3;
    public int MaxItemsPerFeed { get; set; } = 100;
    public int MaxItemsPerResponse { get; set; } = 3000;
    public int MaxSubscriptionsPerUser { get; set; } = 500;

    /// <summary>Test hook: allow fetching private/loopback addresses. Never enable in production.</summary>
    public bool AllowPrivateNetworks { get; set; }

    public string FeedlySearchUrl { get; set; } = "https://cloud.feedly.com/v3/search/feeds";
    public TimeSpan SearchCacheTtl { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// The RSSHub instance that generates feeds for sites without one. Point it at a self-hosted instance to avoid the
    /// rate limits of the public one. The route patterns are read from its /api/radar/rules. A self-hosted instance on a private address also needs
    /// <see cref="AllowPrivateNetworks"/>. Empty turns the RSSHub suggestions off.
    /// </summary>
    public string RssHubUrl { get; set; } = "https://rsshub.rssforever.com";

    /// <summary>How long the downloaded route patterns are kept before they are downloaded again.</summary>
    public TimeSpan RssHubRulesCacheTtl { get; set; } = TimeSpan.FromDays(1);
}
