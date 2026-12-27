using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkeinRss.Options;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

public class ArticleTaggerTests
{
    private static OnnxArticleTagger Tagger(string modelPath, bool enabled = true) =>
        new(Microsoft.Extensions.Options.Options.Create(new TaggingOptions { ModelPath = modelPath, Enabled = enabled }),
            new TestEnvironment(),
            NullLogger<OnnxArticleTagger>.Instance);

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "SkeinRss.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    /// <summary>The model made by tools/export_tagger_model.py, when this machine has it.</summary>
    private static string? ModelFolder() =>
        new[] { Path.Combine(AppContext.BaseDirectory, "models", "ag-news") }
            .Concat(Enumerable.Range(0, 6).Select(up => Path.GetFullPath(
                Path.Combine(Enumerable.Repeat("..", up).Prepend(AppContext.BaseDirectory).Append("SkeinRss").Append("models").Append("ag-news").ToArray()))))
            .FirstOrDefault(p => File.Exists(Path.Combine(p, "model.onnx")) && File.Exists(Path.Combine(p, "vocab.txt")));

    [Test]
    public void Without_the_model_files_nothing_is_tagged_and_nothing_fails()
    {
        using var tagger = Tagger(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));

        tagger.IsAvailable.Should().BeFalse();
        tagger.Tag([new TagInput("Title", "Summary")]).Should().Equal(new string?[] { null });
    }

    [Test]
    public void Tagging_can_be_turned_off()
    {
        using var tagger = Tagger("models/ag-news", enabled: false);

        tagger.IsAvailable.Should().BeFalse();
    }

    [Test]
    public void The_model_tags_each_article_by_its_topic_whatever_the_batch_and_padding()
    {
        var folder = ModelFolder();
        if (folder is null)
        {
            Assert.Ignore("Run tools/export_tagger_model.py to make the model first.");
        }
        using var tagger = Tagger(folder!);

        var tags = tagger.Tag(
        [
            new("Manchester United beat Chelsea 2-1", "A late goal decided the Premier League match at Old Trafford."),
            new("Fed raises interest rates as stocks tumble", "Inflation worries pushed the central bank to act and investors sold shares."),
            new("New Linux kernel released", "The release improves GPU drivers and adds support for new processors."),
            new("UN Security Council votes on sanctions", "Diplomats met amid the election crisis and the president's refusal to step down."),
            new("", ""),
        ]);

        tags.Take(4).Should().Equal("Sports", "Business", "Sci/Tech", "World");
        tags[4].Should().NotBeNull("an empty text still gets the model's best guess");
    }

    [Test]
    public void A_long_text_is_cut_to_the_token_limit()
    {
        var folder = ModelFolder();
        if (folder is null)
        {
            Assert.Ignore("Run tools/export_tagger_model.py to make the model first.");
        }
        using var tagger = Tagger(folder!);

        var tag = tagger.Tag([new("Football match report", string.Join(' ', Enumerable.Repeat("The team won the football match with a late goal.", 400)))]);

        tag.Should().Equal("Sports");
    }
}