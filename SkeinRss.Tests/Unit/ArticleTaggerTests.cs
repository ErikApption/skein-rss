using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

/// <summary>Stage 1: the AG News classifier.</summary>
public class ArticleTaggerTests
{
    [Test]
    public void Without_the_model_files_nothing_is_classified_and_nothing_fails()
    {
        using var tagger = TaggingModels.Coarse(TaggingModels.Options(o => o.ModelPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));

        tagger.IsAvailable.Should().BeFalse();
        tagger.Tag([new TagInput("Title", "Summary")]).Should().Equal(new string?[] { null });
    }

    [Test]
    public void Tagging_can_be_turned_off()
    {
        using var tagger = TaggingModels.Coarse(TaggingModels.Options(o => o.Enabled = false));

        tagger.IsAvailable.Should().BeFalse();
    }

    [Test]
    public void The_model_classifies_each_article_whatever_the_batch_and_padding()
    {
        TaggingModels.Require("ag-news", "model.onnx", "vocab.txt");
        using var tagger = TaggingModels.Coarse();

        var classes = tagger.Tag(
        [
            new("Manchester United beat Chelsea 2-1", "A late goal decided the Premier League match at Old Trafford."),
            new("Fed raises interest rates as stocks tumble", "Inflation worries pushed the central bank to act and investors sold shares."),
            new("New Linux kernel released", "The release improves GPU drivers and adds support for new processors."),
            new("UN Security Council votes on sanctions", "Diplomats met amid the election crisis and the president's refusal to step down."),
            new("", ""),
        ]);

        classes.Take(4).Should().Equal("Sports", "Business", "Sci/Tech", "World");
        classes[4].Should().NotBeNull("an empty text still gets the model's best guess");
    }

    [Test]
    public void A_long_text_is_cut_to_the_token_limit()
    {
        TaggingModels.Require("ag-news", "model.onnx", "vocab.txt");
        using var tagger = TaggingModels.Coarse();

        var tag = tagger.Tag([new("Football match report", string.Join(' ', Enumerable.Repeat("The team won the football match with a late goal.", 400)))]);

        tag.Should().Equal("Sports");
    }
}
