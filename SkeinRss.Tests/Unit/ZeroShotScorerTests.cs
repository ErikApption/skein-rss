using System.Text.Json;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

/// <summary>Stage 2: zero-shot topics with DeBERTa NLI.</summary>
public class ZeroShotScorerTests
{
    private static readonly NliLabels Labels = new(3, Entailment: 0, Contradiction: 2);

    private static IEnumerable<JsonElement> GoldenPairs => TaggingModels.Golden.GetProperty("nli").GetProperty("pairs").EnumerateArray();

    private static double Sigmoid(double x) => 1 / (1 + Math.Exp(-x));

    [Test]
    public void A_score_is_the_softmax_of_entailment_against_contradiction_ignoring_neutral()
    {
        float[] logits = [2, 100, 0, /* next row */ 0, -5, 0, /* next row */ -1, 0, 1];

        OnnxZeroShotScorer.EntailmentScores(logits, Labels).Should().Equal(
            [Math.Exp(2) / (Math.Exp(2) + 1), 0.5, Math.Exp(-1) / (Math.Exp(-1) + Math.Exp(1))],
            (a, b) => Math.Abs(a - b) < 1e-9);
    }

    [Test]
    public void The_label_order_comes_from_labels_json()
    {
        NliLabels.Parse("""["Contradiction", "Neutral", "Entailment"]""").Should().Be(new NliLabels(3, 2, 0));
        var reversed = new NliLabels(3, Entailment: 2, Contradiction: 0);

        OnnxZeroShotScorer.EntailmentScores([3, 0, 0], reversed).Single().Should().BeLessThan(0.5);
    }

    [Test]
    public void Labels_without_entailment_are_rejected()
    {
        var parse = () => NliLabels.Parse("""["positive", "negative"]""");

        parse.Should().Throw<FormatException>().WithMessage("*entailment*");
    }

    [Test]
    public void A_pair_is_cls_text_sep_hypothesis_sep_and_only_the_text_is_cut()
    {
        OnnxZeroShotScorer.Pair([10, 11, 12, 13], [20, 21], maxTokens: 7).Should().Equal(1, 10, 11, 2, 20, 21, 2);
        OnnxZeroShotScorer.Pair([10], [20, 21], maxTokens: 100).Should().Equal(1, 10, 2, 20, 21, 2);
    }

    [Test]
    public void The_dotnet_tokenizer_gives_the_same_ids_as_the_python_one()
    {
        TaggingModels.Require("deberta-nli", "spm.model");
        using var spm = File.OpenRead(Path.Combine(TaggingModels.Folder("deberta-nli"), "spm.model"));
        var tokenizer = OnnxZeroShotScorer.CreateTokenizer(spm);

        GoldenPairs.Should().AllSatisfy(pair =>
            OnnxZeroShotScorer.EncodePair(tokenizer, pair.GetProperty("text").GetString()!, pair.GetProperty("hypothesis").GetString()!, 512)
                .Should().Equal(pair.GetProperty("ids").EnumerateArray().Select(i => i.GetInt64())));
    }

    [Test]
    public void The_exported_model_scores_like_the_original()
    {
        TaggingModels.Require("deberta-nli", "model.onnx", "spm.model", "labels.json");
        using var scorer = TaggingModels.Topics(TaggingModels.Options(o => o.MaxTokens = 512));

        var checks = GoldenPairs.Select(pair =>
        {
            var logits = pair.GetProperty("logits").EnumerateArray().Select(l => l.GetDouble()).ToList();
            var expected = Sigmoid(logits[0] - logits[2]);
            var actual = scorer.Score(pair.GetProperty("text").GetString()!, [pair.GetProperty("hypothesis").GetString()!]).Single();
            return (Hypothesis: pair.GetProperty("hypothesis").GetString(), expected, actual);
        }).ToList();

        // 8 bit weights move the scores a little. 0.1 is far below the gap between a topic that fits and one that does not.
        checks.Should().OnlyContain(c => Math.Abs(c.expected - c.actual) < 0.1, string.Join("; ", checks));
    }

    [Test]
    public void A_football_article_scores_soccer_far_above_finance_and_games()
    {
        TaggingModels.Require("deberta-nli", "model.onnx", "spm.model", "labels.json");
        using var scorer = TaggingModels.Topics();
        string[] topics = ["This text is about soccer.", "This text is about finance.", "This text is about video games."];

        var scores = scorer.Score("Manchester United beat Chelsea 2-1. A late goal decided the Premier League match at Old Trafford.", topics);

        TestContext.Out.WriteLine(string.Join(", ", topics.Zip(scores, (t, s) => $"{t} {s:0.000}")));
        scores.Should().HaveCount(3);
        scores[0].Should().BeGreaterThan(0.9);
        scores[1].Should().BeLessThan(0.3);
        scores[2].Should().BeLessThan(0.3);
    }

    [Test]
    public void Without_the_model_files_nothing_is_scored()
    {
        using var scorer = TaggingModels.Topics(TaggingModels.Options(o => o.TopicModelPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));

        scorer.IsAvailable.Should().BeFalse();
        scorer.Score("text", ["This text is about music."]).Should().BeEmpty();
    }
}
