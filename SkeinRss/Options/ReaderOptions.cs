namespace SkeinRss.Options;

public class ReaderOptions
{
    public const string SectionName = "Reader";

    /// <summary>
    /// Shows the "Mark as read" button on stories, the "Mark all as read" button and the "Unread first" switch. Off by
    /// default, which hides all three. Stories still count as read when opened.
    /// </summary>
    public bool TrackReadArticles { get; set; }
}
