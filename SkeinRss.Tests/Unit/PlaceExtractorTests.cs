using System.Text.Json;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

/// <summary>Places with the NER model, and their clean-up.</summary>
public class PlaceExtractorTests
{
    /// <summary>Tokens laid out over the text one after another, separated as the text has them.</summary>
    private static List<NerToken> Tokens(string text, params (string Value, string Label)[] tokens) =>
        tokens.Aggregate(
            (List: new List<NerToken>(), At: 0),
            (state, t) =>
            {
                var value = t.Value.TrimStart('#');
                var start = text.IndexOf(value, state.At, StringComparison.Ordinal);
                state.List.Add(new NerToken(t.Value, t.Label, start, start + value.Length));
                return (state.List, start + value.Length);
            }).List;

    [Test]
    public void Adjacent_location_tokens_make_one_name_and_other_entities_are_ignored()
    {
        const string text = "Tim Cook flew from New York to Paris for Apple.";
        var tokens = Tokens(text,
            ("Tim", "B-PER"), ("Cook", "I-PER"), ("flew", "O"), ("from", "O"), ("New", "B-LOC"), ("York", "I-LOC"),
            ("to", "O"), ("Paris", "B-LOC"), ("for", "O"), ("Apple", "B-ORG"), (".", "O"));

        OnnxPlaceExtractor.Locations(tokens, text).Should().Equal("New York", "Paris");
    }

    [Test]
    public void Word_pieces_join_their_word_and_follow_its_first_piece()
    {
        const string text = "Protests in Kyiv and Zaporizhzhia";
        var tokens = Tokens(text,
            ("Pro", "O"), ("##test", "B-LOC"), ("##s", "O"), ("in", "O"), ("K", "B-LOC"), ("##y", "O"), ("##iv", "I-LOC"),
            ("and", "O"), ("Za", "B-LOC"), ("##por", "I-LOC"), ("##izhzhia", "I-LOC"));

        OnnxPlaceExtractor.Locations(tokens, text).Should().Equal("Kyiv", "Zaporizhzhia");
    }

    [Test]
    public void A_name_takes_its_punctuation_from_the_text()
    {
        const string text = "the U.S. embassy";
        var tokens = Tokens(text, ("the", "O"), ("U", "B-LOC"), (".", "I-LOC"), ("S", "I-LOC"), (".", "I-LOC"), ("embassy", "O"));

        OnnxPlaceExtractor.Locations(tokens, text).Should().Equal("U.S.");
    }

    [Test]
    public void A_location_after_another_with_a_new_b_label_is_a_second_place()
    {
        const string text = "Paris Berlin";

        OnnxPlaceExtractor.Locations(Tokens(text, ("Paris", "B-LOC"), ("Berlin", "B-LOC")), text).Should().Equal("Paris", "Berlin");
    }

    [Test]
    public void Special_tokens_without_text_are_skipped()
    {
        var tokens = new List<NerToken> { new("[CLS]", "B-LOC", 0, 0), new("Rome", "B-LOC", 0, 4), new("[SEP]", "I-LOC", 0, 0) };

        OnnxPlaceExtractor.Locations(tokens, "Rome").Should().Equal("Rome");
    }

    [TestCase("U.S.", "United States")]
    [TestCase("U.S", "United States")]
    [TestCase("usa", "United States")]
    [TestCase("Britain", "United Kingdom")]
    [TestCase("UAE", "United Arab Emirates")]
    [TestCase("Europe's", "Europe")]
    [TestCase("\"Gaza Strip\"", "Gaza")]
    [TestCase("Kiev", "Kyiv")]
    [TestCase(" Lyon, ", "Lyon")]
    public void Common_variants_get_one_name(string raw, string expected) =>
        new PlaceNames().Normalize(raw).Should().Be(expected);

    [Test]
    public void Names_too_short_to_be_places_are_dropped() => new PlaceNames().Normalize("'s").Should().BeNull();

    [Test]
    public void Places_are_ranked_by_mentions_then_first_mention_and_capped()
    {
        var names = new PlaceNames(new Dictionary<string, string> { ["US"] = "United States" });

        names.Rank(["Paris", "Berlin", "US", "united states", "Rome", "Berlin", "Madrid"], max: 3)
            .Should().Equal("Berlin", "United States", "Paris");
    }

    [Test]
    public void The_model_finds_the_places_of_the_golden_texts()
    {
        TaggingModels.Require("ner", "model.onnx", "vocab.txt", "labels.json");
        using var extractor = TaggingModels.Places(TaggingModels.Options(o => o.MaxPlaces = 5));

        var found = TaggingModels.Golden.GetProperty("ner").EnumerateArray()
            .Select(t => extractor.Extract(t.GetProperty("text").GetString()!))
            .ToList();

        found[0].Should().Equal("Paris", "Berlin", "United States", "New York");
        found[1].Should().Equal("Beijing", "China");
        found[2].Should().Equal("Rio de Janeiro", "Brazil");
    }

    [Test]
    public void The_dotnet_tokenizer_gives_the_same_tokens_as_the_python_one()
    {
        TaggingModels.Require("ner", "vocab.txt");
        using var vocab = File.OpenRead(Path.Combine(TaggingModels.Folder("ner"), "vocab.txt"));
        var tokenizer = OnnxPlaceExtractor.CreateTokenizer(vocab);

        TaggingModels.Golden.GetProperty("ner").EnumerateArray().Should().AllSatisfy(t =>
            tokenizer.EncodeToIds(t.GetProperty("text").GetString()!).Select(i => (long)i)
                .Should().Equal(t.GetProperty("ids").EnumerateArray().Select(i => i.GetInt64())));
    }

    [Test]
    public void Without_the_model_files_nothing_is_found()
    {
        using var extractor = TaggingModels.Places(TaggingModels.Options(o => o.PlaceModelPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));

        extractor.IsAvailable.Should().BeFalse();
        extractor.Extract("Paris").Should().BeEmpty();
    }
}
