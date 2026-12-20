namespace RssSmartfeed.Api.Services.Feeds;

public interface IFeedCategorizer
{
    /// <summary>Picks a category name. Feedly topics win, keyword rules are the fallback.</summary>
    string Categorize(IEnumerable<string> topics, string? title, string? description, string? url);
}

public sealed class FeedCategorizer : IFeedCategorizer
{
    public const string DefaultCategory = "General";

    private static readonly Dictionary<string, string> TopicMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tech"] = "Technology", ["technology"] = "Technology", ["programming"] = "Technology",
        ["news"] = "News", ["politics"] = "News", ["world"] = "News",
        ["science"] = "Science", ["space"] = "Science", ["health"] = "Health",
        ["business"] = "Business", ["finance"] = "Business", ["economics"] = "Business", ["startups"] = "Business",
        ["sports"] = "Sports", ["football"] = "Sports", ["soccer"] = "Sports",
        ["gaming"] = "Gaming", ["games"] = "Gaming",
        ["design"] = "Design", ["art"] = "Design",
        ["entertainment"] = "Entertainment", ["movies"] = "Entertainment", ["music"] = "Entertainment", ["tv"] = "Entertainment",
        ["food"] = "Food", ["cooking"] = "Food", ["travel"] = "Travel",
        ["fashion"] = "Lifestyle", ["lifestyle"] = "Lifestyle", ["diy"] = "Lifestyle",
        ["cars"] = "Automotive", ["automotive"] = "Automotive",
    };

    private static readonly (string Category, string[] Keywords)[] Rules =
    [
        ("Technology", ["tech", "software", "developer", "programming", "github", "linux", "gadget", "ai ", "android", "apple", "cyber", "startup"]),
        ("Science", ["science", "physics", "space", "nasa", "research", "astronomy", "biology"]),
        ("Health", ["health", "medical", "medicine", "fitness", "nutrition"]),
        ("Business", ["business", "finance", "market", "economy", "invest", "bloomberg"]),
        ("Sports", ["sport", "football", "soccer", "nba", "nfl", "tennis", "formula"]),
        ("Gaming", ["game", "gaming", "playstation", "xbox", "nintendo", "steam"]),
        ("Design", ["design", "typography", "ux"]),
        ("Entertainment", ["movie", "film", "music", "celebrity", "tv "]),
        ("Food", ["recipe", "food", "cooking", "kitchen"]),
        ("Travel", ["travel", "tourism", "destination"]),
        ("News", ["news", "times", "post", "herald", "guardian", "reuters", "bbc", "cnn", "politic"]),
    ];

    public string Categorize(IEnumerable<string> topics, string? title, string? description, string? url)
    {
        foreach (var topic in topics)
        {
            var key = topic.Trim();
            if (key.Length == 0)
            {
                continue;
            }

            if (TopicMap.TryGetValue(key, out var mapped))
            {
                return mapped;
            }
        }

        var haystack = $"{title} {description} {url}".ToLowerInvariant();
        foreach (var (category, keywords) in Rules)
        {
            if (keywords.Any(haystack.Contains))
            {
                return category;
            }
        }

        // An unmapped Feedly topic is still better than nothing.
        var first = topics.Select(t => t.Trim()).FirstOrDefault(t => t.Length is > 1 and <= 40);
        return first is null ? DefaultCategory : char.ToUpperInvariant(first[0]) + first[1..].ToLowerInvariant();
    }
}
