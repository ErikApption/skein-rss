using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;
using SkeinRss.Options;

namespace SkeinRss.Services.Tagging;

/// <summary>A topic the zero-shot model can give an article.</summary>
/// <param name="Parent">The stage 1 class the topic belongs to. Null: it is scored for every article.</param>
/// <param name="Index">Position in the catalog. Gives the topic its color.</param>
public sealed record Topic(string Name, string Hypothesis, string? Parent, int Index);

public interface ITopicCatalog
{
    IReadOnlyList<Topic> Topics { get; }

    /// <summary>The topics to score for an article of the coarse class: its own topics and those of any class.</summary>
    IReadOnlyList<Topic> CandidatesFor(string? coarseClass);

    /// <summary>The catalog position of a topic, or -1. Case is ignored.</summary>
    int IndexOf(string name);
}

/// <summary>Thrown when a topics file cannot be used. The message says what to fix.</summary>
public sealed class TopicCatalogException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Loads <c>topics.json</c>: the file at <see cref="TaggingOptions.TopicsPath"/>, or the one built into the app.</summary>
public sealed class TopicCatalog : ITopicCatalog
{
    public const string DefaultHypothesis = "This text is about {name}.";
    private const string BuiltInResource = "SkeinRss.Services.Tagging.topics.json";

    private readonly Dictionary<string, Topic> _byName;

    public TopicCatalog(IOptions<TaggingOptions> options, IHostEnvironment environment)
        : this(Read(options.Value.TopicsPath, environment.ContentRootPath), options.Value.Labels)
    {
    }

    internal TopicCatalog(string json, IReadOnlyList<string> classes)
    {
        Topics = Parse(json, classes);
        _byName = Topics.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<Topic> Topics { get; }

    public IReadOnlyList<Topic> CandidatesFor(string? coarseClass) =>
        [.. Topics.Where(t => t.Parent is null || string.Equals(t.Parent, coarseClass, StringComparison.OrdinalIgnoreCase))];

    public int IndexOf(string name) => _byName.TryGetValue(name.Trim(), out var topic) ? topic.Index : -1;

    /// <summary>The built-in topics, for tests and tools.</summary>
    internal static string BuiltInJson()
    {
        using var stream = typeof(TopicCatalog).Assembly.GetManifestResourceStream(BuiltInResource)
            ?? throw new TopicCatalogException($"The built-in {BuiltInResource} is missing from the app.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static string Read(string? path, string contentRoot)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return BuiltInJson();
        }
        var full = Path.GetFullPath(path, contentRoot);
        try
        {
            return File.ReadAllText(full);
        }
        catch (IOException ex)
        {
            throw new TopicCatalogException($"Tagging:TopicsPath {full} cannot be read: {ex.Message}", ex);
        }
    }

    private sealed record TopicsFile([property: JsonPropertyName("topics")] List<TopicEntry>? Topics);

    private sealed record TopicEntry(
        [property: JsonPropertyName("name")] string? Name,
        [property: JsonPropertyName("hypothesis")] string? Hypothesis,
        [property: JsonPropertyName("parent")] string? Parent);

    private static List<Topic> Parse(string json, IReadOnlyList<string> classes)
    {
        TopicsFile? file;
        try
        {
            file = JsonSerializer.Deserialize<TopicsFile>(json, new JsonSerializerOptions
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
        }
        catch (JsonException ex)
        {
            throw new TopicCatalogException($"The topics file is not valid JSON: {ex.Message}", ex);
        }
        var entries = file?.Topics ?? throw new TopicCatalogException("The topics file has no \"topics\" list.");
        Validate(entries, classes);
        return [.. entries.Select((e, i) => ToTopic(e, i, classes))];
    }

    private static void Validate(List<TopicEntry> entries, IReadOnlyList<string> classes)
    {
        if (entries.Count == 0)
        {
            throw new TopicCatalogException("The topics file has an empty \"topics\" list.");
        }
        if (entries.Any(e => string.IsNullOrWhiteSpace(e.Name)))
        {
            throw new TopicCatalogException("Every topic needs a \"name\".");
        }
        var duplicates = entries
            .GroupBy(e => e.Name!.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();
        if (duplicates.Count > 0)
        {
            throw new TopicCatalogException($"Topics appear more than once: {string.Join(", ", duplicates)}.");
        }
        var unknown = entries
            .Where(e => e.Parent is not null && !classes.Contains(e.Parent.Trim(), StringComparer.OrdinalIgnoreCase))
            .Select(e => $"{e.Name} ({e.Parent})")
            .ToList();
        if (unknown.Count > 0)
        {
            throw new TopicCatalogException(
                $"Unknown parent for {string.Join(", ", unknown)}. Use one of {string.Join(", ", classes)}, or leave it out for any class.");
        }
    }

    private static Topic ToTopic(TopicEntry entry, int index, IReadOnlyList<string> classes)
    {
        var name = entry.Name!.Trim();
        var parent = entry.Parent is null
            ? null
            : classes.First(c => string.Equals(c, entry.Parent.Trim(), StringComparison.OrdinalIgnoreCase));
        var hypothesis = string.IsNullOrWhiteSpace(entry.Hypothesis)
            ? DefaultHypothesis.Replace("{name}", name.ToLowerInvariant(), StringComparison.Ordinal)
            : entry.Hypothesis.Trim();
        return new Topic(name, hypothesis, parent, index);
    }
}
