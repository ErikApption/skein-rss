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
    /// <summary>The user saved the article for later. Removing it from the list deletes the row.</summary>
    SavedForLater = 3,
    /// <summary>The story stayed on screen for 30 seconds or more. Recorded once per article. It does not make the article read.</summary>
    Seen = 4,
    /// <summary>The user said the story does not interest them. A signal against it. The article counts as read.</summary>
    NotInterested = 5,
}

/// <summary>
/// One row each time a user opens, marks read, saves, sees (30 seconds on screen) or is not interested in an article. It is both the analytics log and the reading state:
/// an article is read when it has an <see cref="InteractionKind.Opened"/>, <see cref="InteractionKind.MarkedRead"/> or
/// <see cref="InteractionKind.NotInterested"/> row,
/// saved when it has a <see cref="InteractionKind.SavedForLater"/> row, and the recently read list is the latest
/// opened rows. The state is on the server, so all of a user's devices share it. Rows go when the retention cleanup
/// deletes the item, except that saved items are kept (see <see cref="SkeinRss.Services.Feeds.FeedRefreshService"/>).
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
