using Microsoft.Extensions.DependencyInjection;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

public class TopicCatalogTests
{
    private static readonly string[] Classes = ["World", "Sports", "Business", "Sci/Tech"];

    private static TopicCatalog Load(string json) => new(json, Classes);

    [Test]
    public void The_built_in_topics_cover_the_news_and_have_no_duplicates()
    {
        var catalog = Load(TopicCatalog.BuiltInJson());

        catalog.Topics.Should().HaveCountGreaterThan(40);
        catalog.Topics.Select(t => t.Name.ToLowerInvariant()).Should().OnlyHaveUniqueItems();
        catalog.Topics.Select(t => t.Name).Should().Contain(
            ["Politics", "Entertainment", "Football", "Gaming", "Finance", "Software", "AI", "Movies", "Crypto", "Esports"]);
        catalog.Topics.Should().OnlyContain(t => t.Hypothesis.Length > 0);
        catalog.Topics.Select(t => t.Index).Should().Equal(Enumerable.Range(0, catalog.Topics.Count));
    }

    [Test]
    public void Candidates_are_the_class_topics_and_the_topics_of_any_class()
    {
        var catalog = Load("""
            { "topics": [
              { "name": "Football", "parent": "Sports" },
              { "name": "Finance", "parent": "Business" },
              { "name": "Music" }
            ] }
            """);

        catalog.CandidatesFor("sports").Select(t => t.Name).Should().Equal("Football", "Music");
        catalog.CandidatesFor("Unknown").Select(t => t.Name).Should().Equal("Music");
    }

    [Test]
    public void A_topic_without_a_hypothesis_gets_the_default_sentence()
    {
        var catalog = Load("""{ "topics": [ { "name": "Music" }, { "name": "AI", "hypothesis": "This text is about artificial intelligence." } ] }""");

        catalog.Topics.Select(t => t.Hypothesis).Should().Equal(
            "This text is about music.", "This text is about artificial intelligence.");
    }

    [Test]
    public void Parents_are_matched_without_case_and_stored_as_the_class_is_named()
    {
        Load("""{ "topics": [ { "name": "AI", "parent": "sci/tech" } ] }""").Topics.Single().Parent.Should().Be("Sci/Tech");
    }

    [TestCase("""{ "topics": [] }""", "empty")]
    [TestCase("""{ "other": 1 }""", "no \"topics\"")]
    [TestCase("""{ "topics": [ { "name": " " } ] }""", "needs a \"name\"")]
    [TestCase("""{ "topics": [ { "name": "AI" }, { "name": "ai" } ] }""", "more than once: AI")]
    [TestCase("""{ "topics": [ { "name": "AI", "parent": "Tech" } ] }""", "Unknown parent for AI (Tech)")]
    [TestCase("""not json""", "not valid JSON")]
    public void An_invalid_topics_file_is_rejected_with_a_clear_message(string json, string message)
    {
        var load = () => Load(json);

        load.Should().Throw<TopicCatalogException>().WithMessage($"*{message}*");
    }

    [Test]
    public void Tagging_TopicsPath_replaces_the_built_in_topics()
    {
        var file = Path.Combine(Path.GetTempPath(), $"topics-{Guid.NewGuid():N}.json");
        File.WriteAllText(file, """{ "topics": [ { "name": "Chess" } ] }""");
        try
        {
            var catalog = new TopicCatalog(TaggingModels.Options(o => o.TopicsPath = file), TaggingModels.Environment);

            catalog.Topics.Select(t => t.Name).Should().Equal("Chess");
            catalog.IndexOf("chess").Should().Be(0);
            catalog.IndexOf("Football").Should().Be(-1);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Test]
    public void The_app_resolves_sports_candidates_from_the_built_in_file()
    {
        using var factory = new Integration.AppFactory();

        var catalog = factory.Services.GetRequiredService<ITopicCatalog>();

        var names = catalog.CandidatesFor("Sports").Select(t => t.Name).ToList();
        names.Should().Contain(["Football", "Tennis", "Gaming", "Esports"]).And.NotContain(["Finance", "AI", "Politics"]);
    }
}
