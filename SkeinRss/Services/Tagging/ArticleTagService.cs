using Microsoft.Extensions.Options;
using SkeinRss.Options;

namespace SkeinRss.Services.Tagging;

/// <param name="Coarse">The stage 1 class from an earlier run. Null: stage 1 runs.</param>
public sealed record TagRequest(TagInput Input, string? Coarse = null);

public sealed record ScoredTopic(string Name, double Score);

/// <param name="Coarse">The stage 1 class, or null when it is not known.</param>
/// <param name="Topics">The best topics first, each at least <see cref="TaggingOptions.TopicThreshold"/>.</param>
/// <param name="Places">The places, the most mentioned first.</param>
/// <param name="Failed">A model failed while running. The result holds what the other models found.</param>
public sealed record ArticleTagResult(string? Coarse, IReadOnlyList<ScoredTopic> Topics, IReadOnlyList<string> Places, bool Failed)
{
    public static ArticleTagResult Empty { get; } = new(null, [], [], false);
}

/// <summary>Tags one article: its coarse class, its topics and the places it mentions.</summary>
public interface IArticleTagService
{
    /// <summary>True when at least the topic or the place model can run.</summary>
    bool IsAvailable { get; }

    /// <summary>CPU work: call it off the request thread.</summary>
    ArticleTagResult Tag(TagRequest request);
}

/// <summary>
/// The tagging pipeline. Stage 1, the AG News classifier, picks the coarse class. Stage 2, the zero-shot model, scores
/// only the topics of that class and the topics of any class (all topics when the class is not known). The NER model
/// finds places. Each model is optional and fails on its own: a failing place model still leaves the topics.
/// </summary>
public sealed class ArticleTagService(
    IArticleTagger coarse,
    IZeroShotScorer topics,
    IPlaceExtractor places,
    ITopicCatalog catalog,
    IOptions<TaggingOptions> options,
    ILogger<ArticleTagService> logger) : IArticleTagService
{
    private readonly TaggingOptions _options = options.Value;

    public bool IsAvailable => _options.Enabled && (topics.IsAvailable || places.IsAvailable);

    public ArticleTagResult Tag(TagRequest request)
    {
        if (!_options.Enabled)
        {
            return ArticleTagResult.Empty;
        }
        var coarseClass = request.Coarse is { } known
            ? (Value: known, Failed: false)
            : Stage(() => coarse.IsAvailable ? coarse.Tag([request.Input])[0] : null, "coarse class");
        var foundTopics = Stage(() => Topics(request.Input, coarseClass.Value), "topics");
        var foundPlaces = Stage(() => places.IsAvailable ? [.. places.Extract(request.Input.Text).Take(Math.Max(0, _options.MaxPlaces))] : (IReadOnlyList<string>)[], "places");
        return new ArticleTagResult(
            coarseClass.Value,
            foundTopics.Value ?? [],
            foundPlaces.Value ?? [],
            coarseClass.Failed || foundTopics.Failed || foundPlaces.Failed);
    }

    private IReadOnlyList<ScoredTopic> Topics(TagInput input, string? coarseClass)
    {
        if (!topics.IsAvailable)
        {
            return [];
        }
        var candidates = coarseClass is null ? catalog.Topics : catalog.CandidatesFor(coarseClass);
        var scores = topics.Score(input.Text, [.. candidates.Select(c => c.Hypothesis)]);
        return Best(candidates, scores, _options.TopicThreshold, _options.MaxTopics);
    }

    /// <summary>The topics scoring at least the threshold, best first, at most <paramref name="max"/>. None is forced.</summary>
    internal static IReadOnlyList<ScoredTopic> Best(IReadOnlyList<Topic> candidates, IReadOnlyList<double> scores, double threshold, int max) =>
        [.. candidates
            .Zip(scores, (topic, score) => new ScoredTopic(topic.Name, score))
            .Where(t => t.Score >= threshold)
            .OrderByDescending(t => t.Score)
            .Take(Math.Max(0, max))];

    /// <summary>A stage's value, or (null, failed) when it threw. The other stages run either way.</summary>
    private (T? Value, bool Failed) Stage<T>(Func<T?> run, string what)
    {
        try
        {
            return (run(), false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Tagging could not find the {What} of an article.", what);
            return (default, true);
        }
    }
}
