using System.Collections.Immutable;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Reader;

/// <summary>One version of a news item as published by a single feed.</summary>
public sealed record ArticleItem(
    long Id,
    long SubscriptionId,
    string Title,
    string Summary,
    string Source,
    string? SourceIcon,
    Uri? Link,
    Uri? ImageUrl,
    DateTimeOffset Published,
    string Age,
    string? AccentColor = null,
    ArticleTags? Tags = null);

/// <summary>A composite tile: the lead item and other feeds' versions of the same news.</summary>
public sealed record StoryTile(
    long Id,
    string Title,
    string Summary,
    string Source,
    string? SourceIcon,
    Uri? Link,
    Uri? ImageUrl,
    DateTimeOffset Published,
    string Age,
    string DateHeader,
    bool ShowDateHeader,
    bool IsRead,
    bool IsReadLater,
    IReadOnlyList<ArticleItem> Alternates,
    string? AccentColor = null,
    ArticleTags? Tags = null)
{
    public bool HasAlternates => Alternates.Count > 0;

    public string MoreSources => Alternates.Count == 0
        ? ""
        : $"{Alternates.Count} more {(Alternates.Count == 1 ? "source" : "sources")}: "
          + string.Join(", ", Alternates.Select(a => a.Source).Distinct().Take(4));
}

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
public sealed record Selection(SelectionKind Kind, long Id, string Title)
{
    public static Selection Today { get; } = new(SelectionKind.Today, 0, "Today");
}

/// <summary>A row in the sidebar: a category or a feed.</summary>
public sealed record SidebarItem(SelectionKind Kind, long Id, string Title, string? IconUrl, bool IsCategory)
{
    public bool IsFeed => !IsCategory;

    public string Href => Kind switch
    {
        SelectionKind.All => "all",
        SelectionKind.Category => $"category/{Id}",
        SelectionKind.Feed => $"feed/{Id}",
        _ => "",
    };
}

/// <summary>A feed the user follows.</summary>
public sealed record FollowedSource(long SubscriptionId, string Title, string FeedUrl, string CategoryName, bool CategoryIsAuto, string? IconUrl)
{
    public string Subtitle => $"{CategoryName}{(CategoryIsAuto ? " (auto)" : "")} / {FeedUrl}";
}

/// <summary>A feed found by search.</summary>
public sealed record SearchHit(string FeedUrl, string Title, string Description, string Website, string? IconUrl, IReadOnlyList<string> Topics, long Subscribers)
{
    public string SubscribersText => Subscribers > 0 ? $"{Subscribers:N0} followers" : "";
}

/// <summary>A subscription as shown in the sidebar.</summary>
public sealed record FeedSource(long SubscriptionId, string Title, string FeedUrl, string? IconUrl, long CategoryId, string CategoryName);

/// <summary>A story from the server, before read state and layout are applied.</summary>
public sealed record StoryData(long Id, long CategoryId, ArticleItem Lead, IReadOnlyList<ArticleItem> Alternates, DateTimeOffset Published);

public sealed record ReaderUpdates(
    IReadOnlyList<FeedSource> Feeds,
    IReadOnlyList<StoryData> Stories,
    IReadOnlyList<string> Errors,
    DateTimeOffset LoadedAt);

/// <summary>An article saved for later or recently read. A snapshot, because the server window moves on.</summary>
public sealed record SavedArticle(
    long Id,
    string Title,
    string Summary,
    string Source,
    string? SourceIcon,
    string Link,
    string? ImageUrl,
    DateTimeOffset Published,
    string? AccentColor = null,
    ArticleTags? Tags = null);

/// <summary>A failure with a message that is safe to show to the user.</summary>
public sealed class ReaderException(string message, Exception? inner = null) : Exception(message, inner);
