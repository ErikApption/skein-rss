using System.Text.Json;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SkeinRss.Options;
using SkeinRss.Services.Tagging;

namespace SkeinRss.Tests.Unit;

/// <summary>The model files made by tools/export_tagger_model.py and the golden files of tools/make_golden_files.py.</summary>
internal static class TaggingModels
{
    /// <summary>The SkeinRss project folder, found from the test output folder upwards.</summary>
    public static string AppFolder { get; } = FindAppFolder();

    public static string Folder(string name) => Path.Combine(AppFolder, "models", name);

    /// <summary>Skips the test when this machine has not exported the model.</summary>
    public static void Require(string name, params string[] files)
    {
        if (!files.All(f => File.Exists(Path.Combine(Folder(name), f))))
        {
            Assert.Ignore($"Run tools/export_tagger_model.py to make the {name} model first.");
        }
    }

    public static JsonElement Golden { get; } =
        JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "golden.json"))).RootElement;

    public static IOptions<TaggingOptions> Options(Action<TaggingOptions>? change = null)
    {
        var options = new TaggingOptions();
        change?.Invoke(options);
        return Microsoft.Extensions.Options.Options.Create(options);
    }

    public static IHostEnvironment Environment { get; } = new TestEnvironment();

    public static OnnxArticleTagger Coarse(IOptions<TaggingOptions>? options = null) =>
        new(options ?? Options(), Environment, new InferenceGate(), NullLogger<OnnxArticleTagger>.Instance);

    public static OnnxZeroShotScorer Topics(IOptions<TaggingOptions>? options = null) =>
        new(options ?? Options(), Environment, new InferenceGate(), NullLogger<OnnxZeroShotScorer>.Instance);

    public static OnnxPlaceExtractor Places(IOptions<TaggingOptions>? options = null) =>
        new(options ?? Options(), Environment, new InferenceGate(), new PlaceNames(), NullLogger<OnnxPlaceExtractor>.Instance);

    private static string FindAppFolder() =>
        Enumerable.Range(0, 8)
            .Select(up => Path.GetFullPath(Path.Combine([AppContext.BaseDirectory, .. Enumerable.Repeat("..", up), "SkeinRss"])))
            .FirstOrDefault(p => File.Exists(Path.Combine(p, "SkeinRss.csproj")))
        ?? throw new DirectoryNotFoundException("The SkeinRss project folder was not found above the test output.");

    private sealed class TestEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Test";
        public string ApplicationName { get; set; } = "SkeinRss.Tests";
        public string ContentRootPath { get; set; } = AppFolder;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
