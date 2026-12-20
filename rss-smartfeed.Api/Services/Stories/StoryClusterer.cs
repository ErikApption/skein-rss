using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using RssSmartfeed.Api.Options;

namespace RssSmartfeed.Api.Services.Stories;

/// <param name="Id">Unique item id.</param>
/// <param name="FeedId">Items from the same feed never merge into one story.</param>
/// <param name="GroupKey">Items only merge when their group keys are equal (used for per-category clustering).</param>
public record ClusterItem(
    long Id,
    long FeedId,
    long GroupKey,
    string Title,
    string Summary,
    bool SummaryIsHtml,
    DateTime PublishedUtc,
    bool HasImage);

/// <param name="LeadId">The item shown as the main tile.</param>
/// <param name="AlternateIds">Other versions of the same news, newest first.</param>
public record StoryGroup(long LeadId, IReadOnlyList<long> AlternateIds, DateTime PublishedUtc);

public interface IStoryClusterer
{
    /// <summary>Groups similar items into stories. Returns stories newest first.</summary>
    IReadOnlyList<StoryGroup> Cluster(IReadOnlyCollection<ClusterItem> items);
}

/// <summary>
/// Groups items that report the same news using TF-IDF vectors (title weighted above summary)
/// and cosine similarity against the story centroid. Greedy, oldest first, so one loosely related
/// item cannot chain unrelated stories together.
/// </summary>
public sealed partial class StoryClusterer(IOptions<StoriesOptions> options) : IStoryClusterer
{
    private readonly StoriesOptions _options = options.Value;

    private sealed class Story
    {
        public required List<int> Members { get; init; }
        public required HashSet<long> FeedIds { get; init; }
        public required Dictionary<int, double> Centroid { get; init; }
        public double CentroidNorm;
        public DateTime Min, Max;
        public long GroupKey;
    }

    public IReadOnlyList<StoryGroup> Cluster(IReadOnlyCollection<ClusterItem> items)
    {
        var list = items.OrderBy(i => i.PublishedUtc).ThenBy(i => i.Id).ToList();
        if (list.Count == 0)
        {
            return [];
        }

        if (!_options.Enabled)
        {
            return list.OrderByDescending(i => i.PublishedUtc)
                .Select(i => new StoryGroup(i.Id, [], i.PublishedUtc))
                .ToList();
        }

        var vectors = Vectorize(list);
        var stories = new List<Story>();
        var postings = new Dictionary<int, List<int>>(); // term -> story indexes
        var gap = TimeSpan.FromHours(_options.MaxHoursGap);

        for (var i = 0; i < list.Count; i++)
        {
            var item = list[i];
            var vec = vectors[i];

            var best = -1;
            var bestScore = _options.SimilarityThreshold;
            foreach (var s in CandidateStories(vec, postings))
            {
                var story = stories[s];
                if (story.GroupKey != item.GroupKey
                    || story.FeedIds.Contains(item.FeedId)
                    || item.PublishedUtc - story.Min > gap
                    || story.Max - item.PublishedUtc > gap
                    || story.CentroidNorm == 0)
                {
                    continue;
                }

                var dot = 0.0;
                foreach (var (term, w) in vec)
                {
                    if (story.Centroid.TryGetValue(term, out var c))
                    {
                        dot += w * c;
                    }
                }

                var score = dot / story.CentroidNorm; // item vectors are already unit length
                if (score >= bestScore)
                {
                    bestScore = score;
                    best = s;
                }
            }

            if (best < 0)
            {
                best = stories.Count;
                stories.Add(new Story
                {
                    Members = [],
                    FeedIds = [],
                    Centroid = [],
                    Min = item.PublishedUtc,
                    Max = item.PublishedUtc,
                    GroupKey = item.GroupKey,
                });
            }

            Add(stories[best], best, i, item, vec, postings);
        }

        return stories
            .Select(s => ToGroup(s, list))
            .OrderByDescending(g => g.PublishedUtc)
            .ToList();
    }

    private static IEnumerable<int> CandidateStories(Dictionary<int, double> vec, Dictionary<int, List<int>> postings)
    {
        var seen = new HashSet<int>();
        foreach (var term in vec.Keys)
        {
            if (postings.TryGetValue(term, out var ids))
            {
                foreach (var id in ids)
                {
                    if (seen.Add(id))
                    {
                        yield return id;
                    }
                }
            }
        }
    }

    private static void Add(
        Story story, int storyIndex, int itemIndex, ClusterItem item,
        Dictionary<int, double> vec, Dictionary<int, List<int>> postings)
    {
        story.Members.Add(itemIndex);
        story.FeedIds.Add(item.FeedId);
        story.Min = item.PublishedUtc < story.Min ? item.PublishedUtc : story.Min;
        story.Max = item.PublishedUtc > story.Max ? item.PublishedUtc : story.Max;

        foreach (var (term, w) in vec)
        {
            story.Centroid[term] = story.Centroid.GetValueOrDefault(term) + w;
            if (!postings.TryGetValue(term, out var ids))
            {
                postings[term] = ids = [];
            }

            if (!ids.Contains(storyIndex))
            {
                ids.Add(storyIndex);
            }
        }

        story.CentroidNorm = Math.Sqrt(story.Centroid.Values.Sum(v => v * v));
    }

    private static StoryGroup ToGroup(Story story, List<ClusterItem> list)
    {
        var members = story.Members.Select(m => list[m]).ToList();
        var lead = members
            .OrderByDescending(m => m.HasImage)
            .ThenByDescending(m => m.Summary.Length)
            .ThenBy(m => m.PublishedUtc)
            .ThenBy(m => m.Id)
            .First();
        var alternates = members
            .Where(m => m.Id != lead.Id)
            .OrderByDescending(m => m.PublishedUtc)
            .ThenBy(m => m.Id)
            .Select(m => m.Id)
            .ToList();
        return new StoryGroup(lead.Id, alternates, story.Max);
    }

    /// <summary>Builds L2-normalized TF-IDF vectors. IDF is computed over the given items.</summary>
    private List<Dictionary<int, double>> Vectorize(List<ClusterItem> items)
    {
        var vocabulary = new Dictionary<string, int>();
        var counts = new List<Dictionary<int, double>>(items.Count);
        var documentFrequency = new Dictionary<int, int>();

        foreach (var item in items)
        {
            var tf = new Dictionary<int, double>();
            AddTokens(tf, vocabulary, Tokenize(item.Title), _options.TitleWeight);
            var summary = item.SummaryIsHtml ? StripHtml(item.Summary) : item.Summary;
            AddTokens(tf, vocabulary, Tokenize(summary), 1);
            counts.Add(tf);
            foreach (var term in tf.Keys)
            {
                documentFrequency[term] = documentFrequency.GetValueOrDefault(term) + 1;
            }
        }

        var n = items.Count;
        var vectors = new List<Dictionary<int, double>>(n);
        foreach (var tf in counts)
        {
            var vec = new Dictionary<int, double>(tf.Count);
            var norm = 0.0;
            foreach (var (term, weight) in tf)
            {
                var idf = Math.Log((n + 1.0) / (documentFrequency[term] + 1.0)) + 1.0;
                var value = (1.0 + Math.Log(weight)) * idf;
                vec[term] = value;
                norm += value * value;
            }

            norm = Math.Sqrt(norm);
            if (norm > 0)
            {
                foreach (var term in vec.Keys.ToList())
                {
                    vec[term] /= norm;
                }
            }

            vectors.Add(vec);
        }

        return vectors;
    }

    private static void AddTokens(Dictionary<int, double> tf, Dictionary<string, int> vocabulary, IEnumerable<string> tokens, double weight)
    {
        foreach (var token in tokens)
        {
            if (!vocabulary.TryGetValue(token, out var id))
            {
                vocabulary[token] = id = vocabulary.Count;
            }

            tf[id] = tf.GetValueOrDefault(id) + weight;
        }
    }

    internal static IEnumerable<string> Tokenize(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            yield break;
        }

        var start = -1;
        for (var i = 0; i <= text.Length; i++)
        {
            var isWord = i < text.Length && (char.IsLetterOrDigit(text[i]));
            if (isWord)
            {
                if (start < 0)
                {
                    start = i;
                }

                continue;
            }

            if (start >= 0)
            {
                var token = Normalize(text.AsSpan(start, i - start).ToString().ToLowerInvariant());
                if (token.Length >= 2 && !StopWords.Contains(token))
                {
                    yield return token;
                }

                start = -1;
            }
        }
    }

    // Minimal plural folding ("rates" -> "rate", "banks" -> "bank").
    private static string Normalize(string token) =>
        token.Length > 4 && token.EndsWith('s') && !token.EndsWith("ss") ? token[..^1] : token;

    private static string StripHtml(string html) =>
        WebUtility.HtmlDecode(HtmlTag().Replace(html, " "));

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex HtmlTag();

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "and", "or", "but", "of", "to", "in", "on", "at", "for", "with", "by", "from", "as",
        "is", "are", "was", "were", "be", "been", "it", "its", "this", "that", "these", "those", "will", "has",
        "have", "had", "not", "no", "new", "says", "say", "after", "over", "about", "into", "than", "more",
        "he", "she", "they", "we", "you", "his", "her", "their", "our", "your", "who", "what", "when", "how",
        "why", "can", "could", "would", "should", "may", "also", "just", "up", "out", "amp", "nbsp",
    };
}
