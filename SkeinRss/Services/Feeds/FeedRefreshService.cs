using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkeinRss.Data;
using SkeinRss.Options;

namespace SkeinRss.Services.Feeds;

public interface IFeedRefreshService
{
    /// <summary>
    /// Refreshes the feeds whose cache is older than the TTL. Fresh feeds are skipped without a request.
    /// A failing feed keeps its cached items and records <see cref="Feed.LastError"/>.
    /// Afterwards, feeds whose icon has no computed accent color yet get one, fresh or not.
    /// </summary>
    Task RefreshStaleAsync(IReadOnlyCollection<long> feedIds, CancellationToken ct);
}

public sealed class FeedRefreshService(
    IServiceScopeFactory scopes,
    IFeedFetcher fetcher,
    IAccentColorService accents,
    IFeedUpdateNotifier notifier,
    IOptions<FeedsOptions> options,
    TimeProvider time,
    ILogger<FeedRefreshService> logger) : IFeedRefreshService
{
    private readonly FeedsOptions _options = options.Value;
    private readonly ConcurrentDictionary<long, SemaphoreSlim> _locks = new();
    /// <summary>Icon URLs whose download failed, and when. They are retried after one cache TTL.</summary>
    private readonly ConcurrentDictionary<string, DateTime> _iconFailures = new();
    /// <summary>Article pages already searched for a preview image (found or not), so each is read once per run of the app.</summary>
    private readonly ConcurrentDictionary<string, bool> _pagesSearched = new();
    /// <summary>The most article pages read per feed refresh, so a feed without images is not a flood of requests.</summary>
    private const int MaxPageImageLookups = 10;

    public async Task RefreshStaleAsync(IReadOnlyCollection<long> feedIds, CancellationToken ct)
    {
        var staleBefore = time.GetUtcNow().UtcDateTime - _options.CacheTtl;

        List<long> stale;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            stale = await db.Feeds
                .Where(f => feedIds.Contains(f.Id) && (f.LastFetchedUtc == null || f.LastFetchedUtc < staleBefore))
                .Select(f => f.Id)
                .ToListAsync(ct);
        }

        var updated = new ConcurrentBag<long>();
        await Parallel.ForEachAsync(
            stale,
            new ParallelOptions { MaxDegreeOfParallelism = _options.MaxConcurrentRefreshes, CancellationToken = ct },
            async (id, token) =>
            {
                if (await RefreshOneAsync(id, token))
                {
                    updated.Add(id);
                }
            });
        await UpdateAccentsAsync(feedIds, ct);
        // After the accents, so listeners that reload see the colors too.
        notifier.Notify([.. updated]);
    }

    /// <summary>Returns true when the feed got new items.</summary>
    private async Task<bool> RefreshOneAsync(long feedId, CancellationToken ct)
    {
        var added = 0;
        // One refresh per feed at a time. Concurrent callers wait, then see the fresh cache.
        var gate = _locks.GetOrAdd(feedId, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var feed = await db.Feeds.FindAsync([feedId], ct);
            if (feed is null)
            {
                return false;
            }

            var now = time.GetUtcNow().UtcDateTime;
            if (feed.LastFetchedUtc is { } last && last >= now - _options.CacheTtl)
            {
                return false;
            }

            try
            {
                var result = await fetcher.FetchAsync(feed.Url, feed.ETag, feed.LastModified, ct);
                feed.LastFetchedUtc = now;
                feed.LastError = null;
                if (!result.NotModified && result.Feed is { } parsed)
                {
                    feed.ETag = result.ETag;
                    feed.LastModified = result.LastModified;
                    feed.Title = string.IsNullOrWhiteSpace(feed.Title) ? parsed.Title : feed.Title;
                    feed.SiteUrl ??= parsed.SiteUrl;
                    feed.IconUrl ??= parsed.IconUrl;
                    added = await UpsertItemsAsync(db, feed, parsed, ct);
                }

                await db.SaveChangesAsync(ct);
            }
            catch (FeedFetchException ex)
            {
                // Keep the stale cache. Back off for one TTL so a dead feed is not hammered.
                logger.LogWarning("Refresh of {Url} failed: {Message}", feed.Url, ex.Message);
                feed.LastFetchedUtc = now;
                feed.LastError = ex.Message.Length > 300 ? ex.Message[..300] : ex.Message;
                await db.SaveChangesAsync(ct);
            }

            var cutoff = now.AddDays(-_options.RetentionDays);
            await PurgeOldItemsAsync(db, feedId, cutoff, ct);
        }
        finally
        {
            gate.Release();
        }
        return added > 0;
    }

    /// <summary>
    /// Computes the main color of each feed icon once per icon URL and stores it. A failed download is
    /// retried after one cache TTL.
    /// </summary>
    private async Task UpdateAccentsAsync(IReadOnlyCollection<long> feedIds, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var feeds = await db.Feeds.Where(f => feedIds.Contains(f.Id)).ToListAsync(ct);
        var now = time.GetUtcNow().UtcDateTime;
        var pending = feeds
            .Select(f => (Feed: f, Icon: FeedIcons.Resolve(f.IconUrl, f.SiteUrl)))
            .Where(p => p.Icon is not null && p.Icon != p.Feed.AccentIconUrl
                && !(_iconFailures.TryGetValue(p.Icon, out var failed) && now - failed < _options.CacheTtl))
            .ToList();
        if (pending.Count == 0)
        {
            return;
        }
        var results = new ConcurrentDictionary<long, AccentResult>();
        await Parallel.ForEachAsync(
            pending,
            new ParallelOptions { MaxDegreeOfParallelism = _options.MaxConcurrentRefreshes, CancellationToken = ct },
            async (p, token) => results[p.Feed.Id] = await accents.ComputeAsync(p.Icon!, token));
        foreach (var (feed, icon) in pending)
        {
            var result = results[feed.Id];
            if (result.Final)
            {
                feed.AccentColor = result.Color;
                feed.AccentIconUrl = icon;
                _iconFailures.TryRemove(icon!, out _);
            }
            else
            {
                _iconFailures[icon!] = now;
            }
        }
        await db.SaveChangesAsync(ct);
    }
    /// <summary>
    /// For items that have no image in the feed and none stored, reads the article page for its preview image.
    /// Returns the images found, by item guid.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> FindPageImagesAsync(
        IEnumerable<ParsedItem> items, IReadOnlyDictionary<string, FeedItem> existing, CancellationToken ct)
    {
        var wanted = items
            .Where(i => i.ImageUrl is null && i.Link is not null
                && !(existing.TryGetValue(i.Guid, out var row) && row.ImageUrl is not null)
                && !_pagesSearched.ContainsKey(i.Link))
            .OrderByDescending(i => i.PublishedUtc)
            .Take(MaxPageImageLookups)
            .ToList();
        var found = new ConcurrentDictionary<string, string>();
        // Awaiting inside the iteration, so this stays a loop.
        await Parallel.ForEachAsync(
            wanted,
            new ParallelOptions { MaxDegreeOfParallelism = _options.MaxConcurrentRefreshes, CancellationToken = ct },
            async (item, token) =>
            {
                if (await fetcher.FindPageImageAsync(item.Link!, token) is { } image)
                {
                    found[item.Guid] = image;
                }
            });
        return found;
    }

    /// <summary>Returns how many items are new.</summary>
    private async Task<int> UpsertItemsAsync(AppDbContext db, Feed feed, ParsedFeed parsed, CancellationToken ct)
    {
        var added = 0;
        var existing = await db.FeedItems
            .Where(i => i.FeedId == feed.Id)
            .ToDictionaryAsync(i => i.Guid, ct);
        var pageImages = await FindPageImagesAsync(parsed.Items, existing, ct);

        foreach (var parsedItem in parsed.Items)
        {
            var item = parsedItem with { ImageUrl = parsedItem.ImageUrl ?? pageImages.GetValueOrDefault(parsedItem.Guid) };
            if (existing.TryGetValue(item.Guid, out var row))
            {
                row.Title = item.Title;
                row.Link = item.Link;
                row.Summary = item.Summary;
                row.SummaryIsHtml = item.SummaryIsHtml;
                row.Author = item.Author;
                // A page image found earlier stays when the feed itself has none.
                row.ImageUrl = item.ImageUrl ?? row.ImageUrl;
                continue;
            }

            db.FeedItems.Add(new FeedItem
            {
                FeedId = feed.Id,
                Guid = item.Guid,
                Title = item.Title,
                Link = item.Link,
                Summary = item.Summary,
                SummaryIsHtml = item.SummaryIsHtml,
                Author = item.Author,
                ImageUrl = item.ImageUrl,
                PublishedUtc = item.PublishedUtc,
            });
            added++;
        }
        return added;
    }

    /// <summary>Deletes the items of a feed published before the cutoff. Items a user saved for later stay.</summary>
    internal static Task<int> PurgeOldItemsAsync(AppDbContext db, long feedId, DateTime cutoff, CancellationToken ct) =>
        db.FeedItems
            .Where(i => i.FeedId == feedId && i.PublishedUtc < cutoff)
            .Where(i => !db.ArticleInteractions.Any(a => a.FeedItemId == i.Id && a.Kind == InteractionKind.SavedForLater))
            .ExecuteDeleteAsync(ct);}
