namespace SkeinRss.Models;

/// <summary>One version of a news item as published by a single feed.</summary>
public partial record ArticleItem(
    long Id,
    long SubscriptionId,
    string Title,
    string Summary,
    string Source,
    Uri? Link,
    Uri? ImageUrl,
    DateTimeOffset Published,
    string Age);

/// <summary>A composite tile: the lead item and other feeds' versions of the same news.</summary>
public partial record StoryTile(
    long Id,
    string Title,
    string Summary,
    string Source,
    Uri? Link,
    Uri? ImageUrl,
    DateTimeOffset Published,
    string Age,
    string DateHeader,
    bool ShowDateHeader,
    bool IsRead,
    bool IsReadLater,
    IImmutableList<ArticleItem> Alternates,
    string MoreSources,
    bool HasAlternates,
    double TitleOpacity,
    string ReadLaterLabel);

public enum SelectionKind
{
    Today,
    All,
    Category,
    Feed,
    ReadLater,
    Recent,
}

/// <summary>What the main list shows.</summary>
public partial record Selection(SelectionKind Kind, long Id, string Title)
{
    public static Selection Today { get; } = new(SelectionKind.Today, 0, "Today");
}

/// <summary>A row in the sidebar: a category or a feed.</summary>
public partial record SidebarItem(SelectionKind Kind, long Id, string Title, bool IsCategory, double Indent)
{
    public Selection ToSelection() => new(Kind, Id, Title);
    public bool IsFeed => !IsCategory;
}

/// <summary>A feed the user follows.</summary>
public record FollowedSource(long SubscriptionId, string Title, string FeedUrl, string CategoryName, bool CategoryIsAuto, Uri? IconUrl = null)
{
    public string Subtitle => $"{CategoryName}{(CategoryIsAuto ? " (auto)" : "")} / {FeedUrl}";
}

/// <summary>A feed found by search.</summary>
public record SearchHit(string FeedUrl, string Title, string Description, string Website, Uri? IconUrl, IImmutableList<string> Topics, long Subscribers)
{
    public string TopicsText => string.Join(", ", Topics);
    public string SubscribersText => Subscribers > 0 ? $"{Subscribers:N0} followers" : "";
}

/// <summary>A subscription as shown in the sidebar.</summary>
public record FeedSource(long SubscriptionId, string Title, string FeedUrl, long CategoryId, string CategoryName);

/// <summary>A story from the server, before read state and layout are applied.</summary>
public partial record StoryData(long Id, long CategoryId, ArticleItem Lead, IImmutableList<ArticleItem> Alternates, DateTimeOffset Published);

public record UpdatesResult(
    IImmutableList<FeedSource> Feeds,
    IImmutableList<StoryData> Stories,
    IImmutableList<string> Errors,
    DateTimeOffset LoadedAt);