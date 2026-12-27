using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;
using SkeinRss.Options;

namespace SkeinRss.Services.Tagging;

/// <summary>The text of one article that gets a tag.</summary>
public sealed record TagInput(string Title, string Summary);

public interface IArticleTagger
{
    /// <summary>False when tagging is off or the model files are missing. <see cref="Tag"/> then returns only nulls.</summary>
    bool IsAvailable { get; }

    /// <summary>One tag per input, in the same order. A null tag means the article could not be tagged.</summary>
    IReadOnlyList<string?> Tag(IReadOnlyList<TagInput> articles);
}

/// <summary>
/// Tags articles with textattack/distilbert-base-uncased-ag-news, run through ONNX Runtime on the CPU.
/// The model reads the title and the start of the summary and picks one of its four classes.
/// The model loads on first use.
/// </summary>
public sealed class OnnxArticleTagger(IOptions<TaggingOptions> options, IHostEnvironment environment, ILogger<OnnxArticleTagger> logger)
    : IArticleTagger, IDisposable
{
    private readonly TaggingOptions _options = options.Value;
    private readonly object _gate = new();
    private Loaded? _loaded;
    private bool _loadAttempted;

    private sealed record Loaded(InferenceSession Session, BertTokenizer Tokenizer);

    public bool IsAvailable => Model is not null;

    private Loaded? Model
    {
        get
        {
            lock (_gate)
            {
                if (!_loadAttempted)
                {
                    _loadAttempted = true;
                    _loaded = Load();
                }
                return _loaded;
            }
        }
    }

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
        if (!_options.Enabled)
        {
            return null;
        }
        var folder = Path.GetFullPath(_options.ModelPath, environment.ContentRootPath);
        var modelFile = Path.Combine(folder, "model.onnx");
        var vocabFile = Path.Combine(folder, "vocab.txt");
        if (!File.Exists(modelFile) || !File.Exists(vocabFile))
        {
            logger.LogWarning(
                "Articles are not tagged: {Model} or {Vocab} is missing. Run tools/export_tagger_model.py to make them.",
                modelFile, vocabFile);
            return null;
        }
        try
        {
            using var vocab = File.OpenRead(vocabFile);
            var tokenizer = BertTokenizer.Create(vocab, new BertOptions { LowerCaseBeforeTokenization = true });
            return new Loaded(new InferenceSession(modelFile), tokenizer);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or ArgumentException or InvalidOperationException)
        {
            logger.LogError(ex, "Articles are not tagged: the model in {Folder} could not be loaded.", folder);
            return null;
        }
    }

    private IEnumerable<string?> TagBatch(Loaded model, TagInput[] batch)
    {
        try
        {
            var encoded = batch.Select(a => Encode(model.Tokenizer, a)).ToList();
            var width = encoded.Max(e => e.Count);
            var ids = ToTensor(encoded, width, padding: 0);
            var mask = ToTensor(encoded.Select(e => e.Select(_ => 1L).ToList()).ToList(), width, padding: 0);
            var inputs = new[]
            {
                NamedOnnxValue.CreateFromTensor("input_ids", ids),
                NamedOnnxValue.CreateFromTensor("attention_mask", mask),
            };
            // One run at a time: the feeds refresh in parallel, and the runtime already uses every core for one run.
            lock (_gate)
            {
                using var results = model.Session.Run(inputs);
                var logits = results.First().AsTensor<float>().ToArray();
                return [.. logits.Chunk(_options.Labels.Count).Select(TopLabel)];
            }
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or ArgumentException or InvalidOperationException)
        {
            logger.LogWarning(ex, "A batch of {Count} articles could not be tagged.", batch.Length);
            return batch.Select(_ => (string?)null);
        }
    }

    private List<long> Encode(BertTokenizer tokenizer, TagInput article) =>
        [.. tokenizer.EncodeToIds(
            $"{article.Title.Trim()}. {article.Summary.Trim()}",
            _options.MaxTokens,
            out _,
            out _).Select(id => (long)id)];

    /// <summary>The batch as a rectangle, the short rows filled up to the width.</summary>
    private static DenseTensor<long> ToTensor(IReadOnlyList<List<long>> rows, int width, long padding) =>
        new(rows.SelectMany(r => r.Concat(Enumerable.Repeat(padding, width - r.Count))).ToArray(), [rows.Count, width]);

    private string? TopLabel(float[] logits) =>
        Array.IndexOf(logits, logits.Max()) is var best && best < _options.Labels.Count ? _options.Labels[best] : null;

    public void Dispose() => _loaded?.Session.Dispose();
}
