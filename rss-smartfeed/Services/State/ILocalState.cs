namespace RssSmartfeed.Services.State;

/// <summary>An article saved for later or recently read. A snapshot, because the server window moves on.</summary>
public partial record SavedArticle(long Id, string Title, string Summary, string Source, string Link, string? ImageUrl, DateTimeOffset Published);

/// <summary>Read, read-later and recently-read state. Kept on this device only.</summary>
public interface ILocalState
{
    bool IsRead(long id);
    bool IsReadLater(long id);
    void MarkRead(SavedArticle article);
    void MarkRead(IEnumerable<long> ids);
    bool ToggleReadLater(SavedArticle article);
    IReadOnlyList<SavedArticle> ReadLater { get; }
    IReadOnlyList<SavedArticle> Recent { get; }
}

