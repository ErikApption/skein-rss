namespace SkeinRss.Options;

public class DiagnosticsOptions
{
    public const string SectionName = "Diagnostics";

    /// <summary>
    /// Shows a download button on the story pages and maps <c>/diagnostics/items.json</c>: the cached feed items
    /// of the signed-in user with everything the story grouping uses, and the grouping it produced. Off by default.
    /// </summary>
    public bool Enabled { get; set; }
}