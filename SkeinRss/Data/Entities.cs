using Microsoft.AspNetCore.Identity;

namespace SkeinRss.Data;

public class AppUser : IdentityUser;

/// <summary>A feed shared by all users. Its cached items are shared too.</summary>
public class Feed
{
    public long Id { get; set; }
    public string Url { get; set; } = "";
    public string Title { get; set; } = "";
    public string? SiteUrl { get; set; }
    public string? IconUrl { get; set; }
    /// <summary>Main color of the icon as #rrggbb. Null when the icon has no usable color.</summary>
    public string? AccentColor { get; set; }
    /// <summary>The icon URL <see cref="AccentColor"/> was computed from. Differs from the current icon when the color is out of date.</summary>
    public string? AccentIconUrl { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public DateTime? LastFetchedUtc { get; set; }
    public string? LastError { get; set; }
    public List<FeedItem> Items { get; set; } = [];
}

public class FeedItem
{
    public long Id { get; set; }
    public long FeedId { get; set; }
    public Feed? Feed { get; set; }
    public string Guid { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Link { get; set; }
    public string Summary { get; set; } = "";
    public bool SummaryIsHtml { get; set; }
    public string? Author { get; set; }
    public string? ImageUrl { get; set; }
    public DateTime PublishedUtc { get; set; }
}

public enum InteractionKind
{
    /// <summary>The user opened the article. A signal of interest.</summary>
    Opened = 1,

    /// <summary>The user marked the article read without opening it. Not a signal of interest.</summary>
    MarkedRead = 2,
}

/// <summary>
/// Analytics: one row each time a user opens or marks read a story. The title and summary are those of the
/// <see cref="FeedItem"/>. Rows go when the item is deleted by the retention cleanup.
/// </summary>
public class ArticleInteraction
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public long FeedItemId { get; set; }
    public FeedItem? FeedItem { get; set; }
    public InteractionKind Kind { get; set; }
    public DateTime OccurredUtc { get; set; }
}

public class Category
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsAuto { get; set; }
}

public class Subscription
{
    public long Id { get; set; }
    public string UserId { get; set; } = "";
    public long FeedId { get; set; }
    public Feed? Feed { get; set; }
    public long CategoryId { get; set; }
    public Category? Category { get; set; }
    public string? CustomTitle { get; set; }
}
