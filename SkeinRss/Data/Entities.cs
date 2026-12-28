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

    /// <summary>
    /// The coarse class from stage 1 of tagging (World, Sports, Business, Sci/Tech). Not shown: it picks which topics
    /// stage 2 scores. Null until it has been classified.
    /// </summary>
    public string? Tag { get; set; }

    /// <summary>When the background tagging finished with this item. Null while it waits to be tagged.</summary>
    public DateTime? TaggedUtc { get; set; }

    /// <summary>Failed tagging runs. Past <see cref="SkeinRss.Options.TaggingOptions.MaxAttempts"/> the item is left untagged.</summary>
    public int TagAttempts { get; set; }

    public List<ItemTag> Tags { get; set; } = [];
}

public enum ItemTagKind
{
    /// <summary>A topic from the zero-shot model, such as "AI" or "Football".</summary>
    Topic = 1,
    /// <summary>A place the NER model found, such as "Paris".</summary>
    Place = 2,
}

/// <summary>A tag shown on an article. The rows of an item are in display order (by id) within each kind.</summary>
public class ItemTag
{
    public long Id { get; set; }
    public long FeedItemId { get; set; }
    public FeedItem? FeedItem { get; set; }
    public ItemTagKind Kind { get; set; }
    public string Name { get; set; } = "";
    /// <summary>How sure the topic model was, 0 to 1. Null for places.</summary>
    public double? Score { get; set; }
}

public enum InteractionKind
{
    /// <summary>The user opened the article. A signal of interest.</summary>
    Opened = 1,

    /// <summary>The user marked the article read without opening it. Not a signal of interest.</summary>
    MarkedRead = 2,
    /// <summary>The user saved the article for later. Removing it from the list deletes the row.</summary>
    SavedForLater = 3,
}

/// <summary>
/// One row each time a user opens, marks read or saves an article. It is both the analytics log and the reading state:
/// an article is read when it has an <see cref="InteractionKind.Opened"/> or <see cref="InteractionKind.MarkedRead"/> row,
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
