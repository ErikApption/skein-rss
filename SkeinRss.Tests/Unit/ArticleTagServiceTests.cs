using Microsoft.Extensions.Logging.Abstractions;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

/// <summary>Stand-ins for the three models, with canned answers and a record of what they were asked.</summary>
internal sealed class FakeCoarse(string? answer = "Sports") : IArticleTagger
{
    public bool IsAvailable { get; set; } = true;
    public bool Throws { get; set; }
    public int Calls { get; private set; }

    public IReadOnlyList<string?> Tag(IReadOnlyList<TagInput> articles)
    {
        Calls++;
        return Throws ? throw new InvalidOperationException("boom") : [.. articles.Select(_ => answer)];
    }
}

internal sealed class FakeScorer(Func<string, double>? score = null) : IZeroShotScorer
{
    public bool IsAvailable { get; set; } = true;
    public bool Throws { get; set; }
    public List<IReadOnlyList<string>> Asked { get; } = [];

    public IReadOnlyList<double> Score(string text, IReadOnlyList<string> hypotheses)
    {
        Asked.Add(hypotheses);
        return Throws ? throw new InvalidOperationException("boom") : [.. hypotheses.Select(score ?? (_ => 0.9))];
    }
}

internal sealed class FakePlaces(params string[] places) : IPlaceExtractor
{
    public bool IsAvailable { get; set; } = true;
    public bool Throws { get; set; }
    public List<string> Texts { get; } = [];

    public IReadOnlyList<string> Extract(string text)
    {
        Texts.Add(text);
        return Throws ? throw new InvalidOperationException("boom") : places;
    }
}

public class ArticleTagServiceTests
{
    private const string Topics = """
        { "topics": [
          { "name": "Football", "parent": "Sports", "hypothesis": "football" },
          { "name": "Tennis", "parent": "Sports", "hypothesis": "tennis" },
          { "name": "Finance", "parent": "Business", "hypothesis": "finance" },
          { "name": "Gaming", "hypothesis": "gaming" },
          { "name": "Music", "hypothesis": "music" }
        ] }
        """;

    private static readonly Dictionary<string, double> Scores = new()
    {
        ["football"] = 0.98, ["tennis"] = 0.4, ["finance"] = 0.99, ["gaming"] = 0.75, ["music"] = 0.71,
    };

    private FakeCoarse _coarse = null!;
    private FakeScorer _scorer = null!;
    private FakePlaces _places = null!;

    [SetUp]
    public void SetUp()
    {
        _coarse = new FakeCoarse();
        _scorer = new FakeScorer(h => Scores[h]);
        _places = new FakePlaces("Manchester", "London");
    }

    private ArticleTagService Service(Action<SkeinRss.Options.TaggingOptions>? change = null) =>
        new(_coarse, _scorer, _places, new TopicCatalog(Topics, ["World", "Sports", "Business", "Sci/Tech"]),
            TaggingModels.Options(change), NullLogger<ArticleTagService>.Instance);

    private static TagRequest Request(string? coarse = null) =>
        new(new TagInput("United win the derby", "A late goal in Manchester."), coarse);

    [Test]
    public void Topics_of_the_class_and_of_any_class_are_scored_and_the_best_above_the_threshold_kept()
    {
        var result = Service(o => o.MaxTopics = 2).Tag(Request());

        _scorer.Asked.Single().Should().Equal("football", "tennis", "gaming", "music");
        result.Coarse.Should().Be("Sports");
        result.Topics.Should().Equal(new ScoredTopic("Football", 0.98), new ScoredTopic("Gaming", 0.75));
        result.Places.Should().Equal("Manchester", "London");
        result.Failed.Should().BeFalse();
        _places.Texts.Single().Should().Be("United win the derby. A late goal in Manchester.");
    }

    [Test]
    public void No_topic_is_forced_when_none_reaches_the_threshold()
    {
        Service(o => o.TopicThreshold = 0.99).Tag(Request()).Topics.Should().BeEmpty();
    }

    [Test]
    public void A_known_class_skips_stage_1()
    {
        var result = Service().Tag(Request(coarse: "Business"));

        _coarse.Calls.Should().Be(0);
        _scorer.Asked.Single().Should().Equal("finance", "gaming", "music");
        result.Coarse.Should().Be("Business");
    }

    [Test]
    public void Without_stage_1_every_topic_is_scored()
    {
        _coarse.IsAvailable = false;

        Service().Tag(Request());

        _scorer.Asked.Single().Should().HaveCount(5);
    }

    [Test]
    public void A_failing_place_model_keeps_the_topics_and_marks_the_run_failed()
    {
        _places.Throws = true;

        var result = Service().Tag(Request());

        result.Topics.Should().NotBeEmpty();
        result.Places.Should().BeEmpty();
        result.Failed.Should().BeTrue();
    }

    [Test]
    public void A_failing_topic_model_keeps_the_places()
    {
        _scorer.Throws = true;

        var result = Service().Tag(Request());

        result.Topics.Should().BeEmpty();
        result.Places.Should().Equal("Manchester", "London");
        result.Failed.Should().BeTrue();
    }

    [Test]
    public void Places_are_capped()
    {
        Service(o => o.MaxPlaces = 1).Tag(Request()).Places.Should().Equal("Manchester");
    }

    [Test]
    public void Unavailable_models_give_an_empty_result_and_the_service_is_unavailable()
    {
        _scorer.IsAvailable = false;
        _places.IsAvailable = false;
        var service = Service();

        service.IsAvailable.Should().BeFalse();
        var result = service.Tag(Request());
        result.Topics.Should().BeEmpty();
        result.Places.Should().BeEmpty();
        _scorer.Asked.Should().BeEmpty();
        _places.Texts.Should().BeEmpty();
    }

    [Test]
    public void Turned_off_it_does_nothing()
    {
        var service = Service(o => o.Enabled = false);

        service.IsAvailable.Should().BeFalse();
        service.Tag(Request()).Should().Be(ArticleTagResult.Empty);
        _coarse.Calls.Should().Be(0);
    }
}
