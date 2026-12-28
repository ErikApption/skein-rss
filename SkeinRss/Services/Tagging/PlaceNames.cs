using System.Text.Json;

namespace SkeinRss.Services.Tagging;

/// <summary>
/// Cleans up place names as the NER model finds them: one spelling for common variants ("U.S." and "USA" are
/// "United States", from the built-in <c>place-aliases.json</c>), no possessive "'s", no stray punctuation.
/// Places are not mapped to countries: "Kyiv" stays "Kyiv".
/// </summary>
public sealed class PlaceNames
{
    private const string BuiltInResource = "SkeinRss.Services.Tagging.place-aliases.json";
    private static readonly char[] Clutter = ['"', '\'', '‘', '’', '“', '”', '(', ')', '[', ']', ',', ';', ':', '-', '–', '—'];

    private readonly Dictionary<string, string> _aliases;

    public PlaceNames()
        : this(BuiltInAliases())
    {
    }

    internal PlaceNames(IReadOnlyDictionary<string, string> aliases) =>
        _aliases = aliases
            .GroupBy(a => Key(a.Key), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>The name the tag uses for a place as written, or null when nothing is left of it.</summary>
    public string? Normalize(string raw)
    {
        var name = StripPossessive(raw.Trim().Trim(Clutter).Trim());
        return name.Length < 2 ? null : _aliases.GetValueOrDefault(Key(name), name);
    }

    /// <summary>The distinct places, the most mentioned first, ties by first mention, at most <paramref name="max"/>.</summary>
    public IReadOnlyList<string> Rank(IEnumerable<string> found, int max) =>
        [.. found
            .Select(Normalize)
            .Select((name, index) => (Name: name, Index: index))
            .Where(p => p.Name is not null)
            .GroupBy(p => p.Name!, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Min(p => p.Index))
            .Take(Math.Max(0, max))
            .Select(g => g.First().Name!)];

    /// <summary>Lookups ignore case and a trailing period, so "U.S" (as the model cuts it) and "U.S." match.</summary>
    private static string Key(string name) => name.Trim().TrimEnd('.');

    private static string StripPossessive(string name) =>
        name.EndsWith("'s", StringComparison.OrdinalIgnoreCase) || name.EndsWith("’s", StringComparison.OrdinalIgnoreCase)
            ? name[..^2].TrimEnd()
            : name;

    private static Dictionary<string, string> BuiltInAliases()
    {
        using var stream = typeof(PlaceNames).Assembly.GetManifestResourceStream(BuiltInResource)
            ?? throw new InvalidOperationException($"The built-in {BuiltInResource} is missing from the app.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.GetProperty("aliases")
            .EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.GetString() ?? p.Name);
    }
}
