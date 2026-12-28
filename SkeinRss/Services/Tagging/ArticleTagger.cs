using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.Tokenizers;
using SkeinRss.Options;

namespace SkeinRss.Services.Tagging;

/// <summary>The text of one article that gets tags.</summary>
public sealed record TagInput(string Title, string Summary)
{
    /// <summary>What the models read: the title, then the summary. The models cut it to their token limit.</summary>
    public string Text => $"{Title.Trim()}. {Summary.Trim()}";
}

/// <summary>Stage 1: a coarse class for each article (by default World, Sports, Business or Sci/Tech).</summary>
public interface IArticleTagger
{
    /// <summary>False when tagging is off or the model files are missing. <see cref="Tag"/> then returns only nulls.</summary>
    bool IsAvailable { get; }

    /// <summary>One class per input, in the same order. A null class means the article could not be classified.</summary>
    IReadOnlyList<string?> Tag(IReadOnlyList<TagInput> articles);
}

/// <summary>
/// Classifies articles with textattack/distilbert-base-uncased-ag-news, run through ONNX Runtime on the CPU.
/// The model loads on first use.
/// </summary>
public sealed class OnnxArticleTagger(
    IOptions<TaggingOptions> options,
    IHostEnvironment environment,
    InferenceGate gate,
    ILogger<OnnxArticleTagger> logger) : IArticleTagger, IDisposable
{
    private readonly TaggingOptions _options = options.Value;
    private LazyModel<Loaded>? _model;

    private sealed record Loaded(InferenceSession Session, BertTokenizer Tokenizer) : IDisposable
    {
        public void Dispose() => Session.Dispose();
    }

    // Built on first use (it cannot be a field initializer, which may not call Load). Building it does not load the model.
    private Loaded? Model => LazyInitializer.EnsureInitialized(ref _model, () => new LazyModel<Loaded>(Load)).Value;

    public bool IsAvailable => Model is not null;

    public IReadOnlyList<string?> Tag(IReadOnlyList<TagInput> articles)
    {
        if (articles.Count == 0 || Model is not { } model)
        {
            return [.. articles.Select(_ => (string?)null)];
        }
        return [.. articles.Chunk(Math.Max(1, _options.BatchSize)).SelectMany(batch => TagBatch(model, batch))];
    }

    private Loaded? Load()
    {
        if (!_options.Enabled
            || OnnxModels.FindFolder(_options.ModelPath, environment.ContentRootPath, ["model.onnx", "vocab.txt"], "coarse classes", logger) is not { } folder)
        {
            return null;
        }
        try
        {
            using var vocab = File.OpenRead(Path.Combine(folder, "vocab.txt"));
            var tokenizer = BertTokenizer.Create(vocab, new BertOptions { LowerCaseBeforeTokenization = true });
            return new Loaded(OnnxModels.CreateSession(Path.Combine(folder, "model.onnx")), tokenizer);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or ArgumentException or InvalidOperationException)
        {
            logger.LogError(ex, "No coarse classes: the model in {Folder} could not be loaded.", folder);
            return null;
        }
    }

    private IEnumerable<string?> TagBatch(Loaded model, TagInput[] batch)
    {
        try
        {
            var rows = batch.Select(a => Encode(model.Tokenizer, a)).ToList();
            var (logits, _) = gate.Run(() => OnnxModels.Run(model.Session, rows, padding: 0));
            return [.. logits.Chunk(_options.Labels.Count).Select(TopLabel)];
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or ArgumentException or InvalidOperationException)
        {
            logger.LogWarning(ex, "A batch of {Count} articles could not be classified.", batch.Length);
            return batch.Select(_ => (string?)null);
        }
    }

    private IReadOnlyList<long> Encode(BertTokenizer tokenizer, TagInput article) =>
        [.. tokenizer.EncodeToIds(article.Text, _options.MaxTokens, out _, out _).Select(id => (long)id)];

    private string? TopLabel(float[] logits) =>
        Array.IndexOf(logits, logits.Max()) is var best && best < _options.Labels.Count ? _options.Labels[best] : null;

    public void Dispose() => _model?.Dispose();
}
