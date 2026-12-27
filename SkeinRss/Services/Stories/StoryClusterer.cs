using Microsoft.Extensions.Options;
using SkeinRss.Options;

namespace SkeinRss.Services.Stories;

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
/// over the terms from <see cref="ITermExtractor"/> (stop words removed, words stemmed), and cosine similarity against the story centroid. Greedy, oldest first, so one loosely related
/// item cannot chain unrelated stories together.
/// </summary>
public sealed class StoryClusterer(IOptions<StoriesOptions> options, ITermExtractor terms) : IStoryClusterer
{
    private readonly StoriesOptions _options = options.Value;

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
        var builder = new StoryBuilder(TimeSpan.FromDays(_options.ClusterWindowDays), _options.SimilarityThreshold);

        return list
            .Select((item, index) => (item, index, vector: vectors[index]))
            .Aggregate(builder, (b, x) => b.Place(x.item, x.index, x.vector))
            .Stories
            .Select(s => ToGroup(s, list))
            .OrderByDescending(g => g.PublishedUtc)
            .ToList();
    }

    /// <summary>One story: the items so far, the feeds they came from and the sum of their term vectors.</summary>
    private sealed record Story(
        IReadOnlyList<int> Members,
        IReadOnlyList<long> FeedIds,
        IReadOnlyDictionary<int, double> Centroid,
        double CentroidNorm,
        DateTime Min,
        DateTime Max,
        long GroupKey)
    {
        public static Story StartedBy(ClusterItem item) =>
            new([], [], new Dictionary<int, double>(), 0, item.PublishedUtc, item.PublishedUtc, item.GroupKey);

        /// <summary>Whether the item may join: same group, a new feed, within the time window of the story.</summary>
        public bool Accepts(ClusterItem item, TimeSpan window) =>
            GroupKey == item.GroupKey
            && !FeedIds.Contains(item.FeedId)
            && item.PublishedUtc - Min <= window
            && Max - item.PublishedUtc <= window
            && CentroidNorm != 0;

        /// <summary>Cosine similarity to an item's vector. Item vectors are already unit length.</summary>
        public double Similarity(Dictionary<int, double> vector) =>
            vector
                .Where(term => Centroid.ContainsKey(term.Key))
                .Sum(term => term.Value * Centroid[term.Key])
            / CentroidNorm;

        public Story With(ClusterItem item, int itemIndex, Dictionary<int, double> vector)
        {
            var centroid = Centroid
                .Concat(vector)
                .GroupBy(term => term.Key)
                .ToDictionary(g => g.Key, g => g.Sum(term => term.Value));

            return this with
            {
                Members = [.. Members, itemIndex],
                FeedIds = [.. FeedIds, item.FeedId],
                Centroid = centroid,
                CentroidNorm = Math.Sqrt(centroid.Values.Sum(v => v * v)),
                Min = item.PublishedUtc < Min ? item.PublishedUtc : Min,
                Max = item.PublishedUtc > Max ? item.PublishedUtc : Max,
            };
        }
    }

    /// <summary>
    /// Places items one at a time, oldest first, in the story they are most like or in a new one.
    /// An index from term to stories keeps the search to the stories that share a term with the item.
    /// </summary>
    private sealed class StoryBuilder(TimeSpan window, double threshold)
    {
        private readonly List<Story> _stories = [];
        private readonly Dictionary<int, List<int>> _storiesByTerm = [];

        public IReadOnlyList<Story> Stories => _stories;

        public StoryBuilder Place(ClusterItem item, int itemIndex, Dictionary<int, double> vector)
        {
            var storyIndex = BestStoryFor(item, vector) ?? StartStory(item);
            _stories[storyIndex] = _stories[storyIndex].With(item, itemIndex, vector);
            IndexTerms(storyIndex, vector);
            return this;
        }

        /// <summary>The most similar story that accepts the item and reaches the threshold. The later one wins a tie.</summary>
        private int? BestStoryFor(ClusterItem item, Dictionary<int, double> vector) =>
            CandidateStories(vector)
                .Where(index => _stories[index].Accepts(item, window))
                .Select(index => (index, score: _stories[index].Similarity(vector)))
                .Where(c => c.score >= threshold)
                .Aggregate(((int index, double score)?)null, (best, c) => best is null || c.score >= best.Value.score ? c : best)
                ?.index;

        /// <summary>The stories that share a term with the vector, each once, in order of first match.</summary>
        private IEnumerable<int> CandidateStories(Dictionary<int, double> vector) =>
            vector.Keys
                .Where(_storiesByTerm.ContainsKey)
                .SelectMany(term => _storiesByTerm[term])
                .Distinct();

        private int StartStory(ClusterItem item)
        {
            _stories.Add(Story.StartedBy(item));
            return _stories.Count - 1;
        }

        private void IndexTerms(int storyIndex, Dictionary<int, double> vector) =>
            vector.Keys
                .Select(term => _storiesByTerm.TryGetValue(term, out var ids) ? ids : _storiesByTerm[term] = [])
                .Where(ids => !ids.Contains(storyIndex))
                .ToList()
                .ForEach(ids => ids.Add(storyIndex));
    }

    private static StoryGroup ToGroup(Story story, List<ClusterItem> list)
    {
        var members = story.Members.Select(m => list[m]).ToList();
        var lead = members
            .OrderByDescending(m => m.PublishedUtc)
            .ThenByDescending(m => m.HasImage)
            .ThenByDescending(m => m.Summary.Length)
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
        var extracted = items.Select(i => terms.Extract(i.Title, i.Summary, i.SummaryIsHtml)).ToList();

        // Term ids in order of first appearance, title terms before summary terms.
        var vocabulary = extracted
            .SelectMany(t => t.Title.Concat(t.Summary))
            .Distinct()
            .Select((token, id) => (token, id))
            .ToDictionary(x => x.token, x => x.id);

        var termCounts = extracted.Select(t => CountTerms(t, vocabulary)).ToList();

        var documentFrequency = termCounts
            .SelectMany(tf => tf.Keys)
            .GroupBy(term => term)
            .ToDictionary(g => g.Key, g => g.Count());

        return termCounts.Select(tf => Normalize(Weigh(tf, documentFrequency, items.Count))).ToList();
    }

    /// <summary>How often each term occurs in an item. A title term counts <see cref="StoriesOptions.TitleWeight"/> times.</summary>
    private Dictionary<int, double> CountTerms(ItemTerms item, Dictionary<string, int> vocabulary) =>
        item.Title.Select(token => (id: vocabulary[token], weight: _options.TitleWeight))
            .Concat(item.Summary.Select(token => (id: vocabulary[token], weight: 1.0)))
            .GroupBy(x => x.id)
            .ToDictionary(g => g.Key, g => g.Sum(x => x.weight));

    /// <summary>Sublinear term frequency times inverse document frequency.</summary>
    private static Dictionary<int, double> Weigh(Dictionary<int, double> tf, Dictionary<int, int> documentFrequency, int documentCount) =>
        tf.ToDictionary(
            term => term.Key,
            term => (1.0 + Math.Log(term.Value)) * (Math.Log((documentCount + 1.0) / (documentFrequency[term.Key] + 1.0)) + 1.0));

    /// <summary>Scales a vector to length one. An empty vector stays as it is.</summary>
    private static Dictionary<int, double> Normalize(Dictionary<int, double> vector)
    {
        var norm = Math.Sqrt(vector.Values.Sum(v => v * v));
        return norm > 0 ? vector.ToDictionary(term => term.Key, term => term.Value / norm) : vector;
    }
}