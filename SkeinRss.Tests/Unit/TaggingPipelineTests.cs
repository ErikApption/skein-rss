using Microsoft.Extensions.Logging.Abstractions;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

/// <summary>The whole pipeline with the real models and the built-in topics. Skipped where the models are not exported.</summary>
public class TaggingPipelineTests
{
    private static readonly (string Title, string Summary, string Topic, string Place)[] Articles =
    [
        ("England beat Australia at Lord's", "Rain delayed play in London before England's bowlers won the cricket test on the final day.", "Cricket", "England"),
        ("OpenAI releases a new model", "The San Francisco company says its artificial intelligence model writes code and answers questions faster.", "AI", "San Francisco"),
        ("Fed raises interest rates again", "Inflation stayed high in the United States, and stocks fell on Wall Street after the decision.", "Economy", "United States"),
        ("Floods hit southern Brazil", "Heavy rain killed dozens in Rio Grande do Sul and forced thousands from their homes.", "Disasters", "Brazil"),
        ("Nintendo shows the next Zelda", "The video game comes to the Switch 2 next spring, the company said at its showcase in Kyoto.", "Gaming", "Kyoto"),
    ];

    [Test]
    public void Real_articles_get_fitting_topics_and_their_places()
    {
        TaggingModels.Require("ag-news", "model.onnx", "vocab.txt");
        TaggingModels.Require("deberta-nli", "model.onnx", "spm.model", "labels.json");
        TaggingModels.Require("ner", "model.onnx", "vocab.txt", "labels.json");
        var options = TaggingModels.Options();
        using var coarse = TaggingModels.Coarse(options);
        using var topics = TaggingModels.Topics(options);
        using var places = TaggingModels.Places(options);
        var service = new ArticleTagService(coarse, topics, places,
            new TopicCatalog(TopicCatalog.BuiltInJson(), options.Value.Labels), options, NullLogger<ArticleTagService>.Instance);

        var results = Articles.Select(a => (Article: a, Result: service.Tag(new TagRequest(new TagInput(a.Title, a.Summary))))).ToList();

        results.ForEach(r => TestContext.Out.WriteLine(
            $"{r.Article.Title}: [{r.Result.Coarse}] {string.Join(", ", r.Result.Topics.Select(t => $"{t.Name} {t.Score:0.00}"))} | {string.Join(", ", r.Result.Places)}"));
        results.Should().AllSatisfy(r =>
        {
            r.Result.Failed.Should().BeFalse();
            r.Result.Topics.Select(t => t.Name).Should().Contain(r.Article.Topic, r.Article.Title);
            r.Result.Places.Should().Contain(r.Article.Place, r.Article.Title);
            r.Result.Topics.Should().HaveCountLessThanOrEqualTo(3);
            r.Result.Places.Should().HaveCountLessThanOrEqualTo(3);
        });
    }
}
