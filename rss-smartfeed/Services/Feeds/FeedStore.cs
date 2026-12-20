using System.Globalization;
using RssSmartfeed.Services.Api;
using RssSmartfeed.Services.State;

namespace RssSmartfeed.Services.Feeds;

/// <summary>Turns the server's updates into sidebar entries and story tiles, and applies the local read state.</summary>
public interface IFeedStore
{
    Task<IImmutableList<SidebarItem>> GetSidebarAsync(CancellationToken ct);
    Task<IImmutableList<StoryTile>> GetTilesAsync(Selection selection, string query, CancellationToken ct);

    /// <summary>Failed feeds from the last load, as short messages.</summary>
    Task<string> GetNoticeAsync(CancellationToken ct);

    /// <summary>Drops the cached updates so the next read asks the server again.</summary>
    void Invalidate();

    void MarkRead(StoryTile tile);
    bool ToggleReadLater(StoryTile tile);
    Task MarkAllReadAsync(Selection selection, string query, CancellationToken ct);
}

public sealed class FeedStore(IRssApi api, ILocalState local) : IFeedStore
{
    private const int TodayDays = 1;
    private const int ArchiveDays = 7;

    private readonly object _gate = new();
    private readonly Dictionary<int, Task<UpdatesResult>> _cache = [];

    public async Task<IImmutableList<SidebarItem>> GetSidebarAsync(CancellationToken ct)
    {
        var updates = await GetAsync(TodayDays, ct);
        var items = ImmutableList.CreateBuilder<SidebarItem>();
        items.Add(new SidebarItem(SelectionKind.All, 0, "All", IsCategory: false, Indent: 0));

        foreach (var category in updates.Feeds.GroupBy(f => (f.CategoryId, f.CategoryName)).OrderBy(g => g.Key.CategoryName, StringComparer.CurrentCultureIgnoreCase))
        {
            items.Add(new SidebarItem(SelectionKind.Category, category.Key.CategoryId, category.Key.CategoryName, IsCategory: true, Indent: 0));
            foreach (var feed in category.OrderBy(f => f.Title, StringComparer.CurrentCultureIgnoreCase))
            {
                items.Add(new SidebarItem(SelectionKind.Feed, feed.SubscriptionId, feed.Title, IsCategory: false, Indent: 18));
            }
        }

        return items.ToImmutable();
    }

    public async Task<IImmutableList<StoryTile>> GetTilesAsync(Selection selection, string query, CancellationToken ct)
    {
        IEnumerable<StoryData> stories;
        var byDate = true;
        switch (selection.Kind)
        {
            case SelectionKind.ReadLater:
                stories = local.ReadLater.Select(FromSaved);
                byDate = false;
                break;
            case SelectionKind.Recent:
                stories = local.Recent.Select(FromSaved);
                byDate = false;
                break;
            default:
                var updates = await GetAsync(selection.Kind == SelectionKind.Today ? TodayDays : ArchiveDays, ct);
                stories = selection.Kind switch
                {
                    SelectionKind.Category => updates.Stories.Where(s => s.CategoryId == selection.Id),
                    SelectionKind.Feed => updates.Stories.Where(s =>
                        s.Lead.SubscriptionId == selection.Id || s.Alternates.Any(a => a.SubscriptionId == selection.Id)),
                    _ => updates.Stories,
                };
                break;
        }

        return ToTiles(Filter(stories, query), byDate);
    }

    public async Task<string> GetNoticeAsync(CancellationToken ct)
    {
        var updates = await GetAsync(TodayDays, ct);
        return updates.Errors.Count switch
        {
            0 => "",
            1 => updates.Errors[0],
            _ => $"{updates.Errors.Count} feeds could not be refreshed. Latest cached items are shown.",
        };
    }

    public void Invalidate()
    {
        lock (_gate)
        {
            _cache.Clear();
        }
    }

    public void MarkRead(StoryTile tile) => local.MarkRead(ToSaved(tile));

    public bool ToggleReadLater(StoryTile tile) => local.ToggleReadLater(ToSaved(tile));

    public async Task MarkAllReadAsync(Selection selection, string query, CancellationToken ct)
    {
        var tiles = await GetTilesAsync(selection, query, ct);
        local.MarkRead(tiles.Select(t => t.Id));
    }

    private Task<UpdatesResult> GetAsync(int days, CancellationToken ct)
    {
        lock (_gate)
        {
            if (!_cache.TryGetValue(days, out var task))
            {
                // The shared task must not be cancelled by one caller.
                task = api.GetUpdatesAsync(days, CancellationToken.None);
                _cache[days] = task;

                // Failures are not cached, so the next read asks the server again.
                var loading = task;
                _ = loading.ContinueWith(
                    t =>
                    {
                        lock (_gate)
                        {
                            if (_cache.TryGetValue(days, out var current) && ReferenceEquals(current, t))
                            {
                                _cache.Remove(days);
                            }
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously,
                    TaskScheduler.Default);
            }

            return task.WaitAsync(ct);
        }
    }

    private static IEnumerable<StoryData> Filter(IEnumerable<StoryData> stories, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return stories;
        }

        var q = query.Trim();
        bool Matches(ArticleItem a) =>
            a.Title.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || a.Summary.Contains(q, StringComparison.CurrentCultureIgnoreCase)
            || a.Source.Contains(q, StringComparison.CurrentCultureIgnoreCase);
        return stories.Where(s => Matches(s.Lead) || s.Alternates.Any(Matches));
    }

    /// <summary>Saved lists keep the order the user made them in. Everything else is newest first with day headers.</summary>
    private IImmutableList<StoryTile> ToTiles(IEnumerable<StoryData> stories, bool byDate)
    {
        var tiles = ImmutableList.CreateBuilder<StoryTile>();
        DateOnly? previousDay = null;

        foreach (var story in byDate ? stories.OrderByDescending(s => s.Published) : stories)
        {
            var lead = story.Lead;
            var local_ = lead.Published.ToLocalTime();
            var day = DateOnly.FromDateTime(local_.DateTime);
            var isRead = local.IsRead(lead.Id);
            var saved = local.IsReadLater(lead.Id);
            var more = story.Alternates.Count == 0
                ? ""
                : $"{story.Alternates.Count} more {(story.Alternates.Count == 1 ? "source" : "sources")}: "
                  + string.Join(", ", story.Alternates.Select(a => a.Source).Distinct().Take(4));

            tiles.Add(new StoryTile(
                lead.Id,
                lead.Title,
                lead.Summary,
                lead.Source,
                lead.Link,
                lead.ImageUrl,
                lead.Published,
                lead.Age,
                local_.ToString("MMM d, yyyy", CultureInfo.CurrentCulture),
                byDate && previousDay != day,
                isRead,
                saved,
                story.Alternates,
                more,
                story.Alternates.Count > 0,
                isRead ? 0.55 : 1.0,
                saved ? "Saved" : "Save for later"));
            previousDay = day;
        }

        return tiles.ToImmutable();
    }

    private static StoryData FromSaved(SavedArticle a)
    {
        var item = new ArticleItem(
            a.Id,
            0,
            a.Title,
            a.Summary,
            a.Source,
            Uri.TryCreate(a.Link, UriKind.Absolute, out var link) ? link : null,
            Uri.TryCreate(a.ImageUrl, UriKind.Absolute, out var image) ? image : null,
            a.Published,
            AgeFormatter.FormatAge(DateTimeOffset.UtcNow - a.Published));
        return new StoryData(a.Id, 0, item, ImmutableList<ArticleItem>.Empty, a.Published);
    }

    private static SavedArticle ToSaved(StoryTile t) =>
        new(t.Id, t.Title, t.Summary, t.Source, t.Link?.AbsoluteUri ?? "", t.ImageUrl?.AbsoluteUri, t.Published);
}
