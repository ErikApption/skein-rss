using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.Tokenizers;
using SkeinRss.Options;

namespace SkeinRss.Services.Tagging;

/// <summary>Stage 2: how well a text matches each of a list of statements ("This text is about football.").</summary>
public interface IZeroShotScorer
{
    bool IsAvailable { get; }

    /// <summary>
    /// One score from 0 to 1 per hypothesis, in the same order: how likely the text entails it. Each is judged on
    /// its own, so several can be high. Empty when the model is not available. A failed run throws.
    /// </summary>
    IReadOnlyList<double> Score(string text, IReadOnlyList<string> hypotheses);
}

/// <summary>
/// Zero-shot topics with MoritzLaurer/DeBERTa-v3-base-mnli-fever-anli, a natural language inference model, run through
/// ONNX Runtime on the CPU. Each (text, hypothesis) pair is one row of a batch. The score of a hypothesis is the
/// softmax of the entailment and contradiction logits, as in the Hugging Face zero-shot pipeline with several labels.
/// </summary>
public sealed class OnnxZeroShotScorer(
    IOptions<TaggingOptions> options,
    IHostEnvironment environment,
    InferenceGate gate,
    ILogger<OnnxZeroShotScorer> logger) : IZeroShotScorer, IDisposable
{
    // Special tokens of the DeBERTa v3 vocabulary.
    private const long Padding = 0;
    private const long Start = 1;
    private const long Separator = 2;

    private readonly TaggingOptions _options = options.Value;
    private LazyModel<Loaded>? _model;

    private sealed record Loaded(InferenceSession Session, SentencePieceTokenizer Tokenizer, NliLabels Labels) : IDisposable
    {
        public void Dispose() => Session.Dispose();
    }

    // Built on first use (it cannot be a field initializer, which may not call Load). Building it does not load the model.
    private Loaded? Model => LazyInitializer.EnsureInitialized(ref _model, () => new LazyModel<Loaded>(Load)).Value;

    public bool IsAvailable => Model is not null;

    public IReadOnlyList<double> Score(string text, IReadOnlyList<string> hypotheses)
    {
        if (hypotheses.Count == 0 || Model is not { } model)
        {
            return [];
        }
        var textIds = Ids(model.Tokenizer, text);
        var rows = hypotheses
            .Select(h => Pair(textIds, Ids(model.Tokenizer, h), _options.MaxTokens))
            .Chunk(Math.Max(1, _options.BatchSize))
            .ToList();
        return [.. rows.SelectMany(batch => ScoreBatch(model, batch))];
    }

    private IEnumerable<double> ScoreBatch(Loaded model, IReadOnlyList<long>[] batch)
    {
        var (logits, _) = gate.Run(() => OnnxModels.Run(model.Session, batch, Padding));
        return EntailmentScores(logits, model.Labels);
    }

    /// <summary>For each row of logits, softmax over entailment and contradiction, the entailment part.</summary>
    internal static IEnumerable<double> EntailmentScores(float[] logits, NliLabels labels) =>
        logits.Chunk(labels.Count).Select(row => Sigmoid(row[labels.Entailment] - row[labels.Contradiction]));

    /// <summary>The softmax of two values, for the first, is the sigmoid of their difference.</summary>
    private static double Sigmoid(double x) => 1 / (1 + Math.Exp(-x));

    /// <summary><c>[CLS] text [SEP] hypothesis [SEP]</c>, the text cut so the whole pair fits in <paramref name="maxTokens"/>.</summary>
    internal static IReadOnlyList<long> Pair(IReadOnlyList<long> text, IReadOnlyList<long> hypothesis, int maxTokens)
    {
        var room = Math.Max(0, maxTokens - hypothesis.Count - 3);
        return [Start, .. text.Take(room), Separator, .. hypothesis, Separator];
    }

    /// <summary>A text and a hypothesis as the model reads them.</summary>
    internal static IReadOnlyList<long> EncodePair(SentencePieceTokenizer tokenizer, string text, string hypothesis, int maxTokens) =>
        Pair(Ids(tokenizer, text), Ids(tokenizer, hypothesis), maxTokens);

    /// <summary>The DeBERTa v3 tokenizer, as the model folder has it.</summary>
    internal static SentencePieceTokenizer CreateTokenizer(Stream spm) =>
        SentencePieceTokenizer.Create(spm, addBeginningOfSentence: false, addEndOfSentence: false);

    private static IReadOnlyList<long> Ids(SentencePieceTokenizer tokenizer, string text) =>
        [.. tokenizer.EncodeToIds(text, addBeginningOfSentence: false, addEndOfSentence: false).Select(id => (long)id)];

    private Loaded? Load()
    {
        if (!_options.Enabled
            || OnnxModels.FindFolder(_options.TopicModelPath, environment.ContentRootPath, ["model.onnx", "spm.model", "labels.json"], "topic tags", logger) is not { } folder)
        {
            return null;
        }
        try
        {
            var labels = NliLabels.Parse(File.ReadAllText(Path.Combine(folder, "labels.json")));
            using var spm = File.OpenRead(Path.Combine(folder, "spm.model"));
            var tokenizer = CreateTokenizer(spm);
            return new Loaded(OnnxModels.CreateSession(Path.Combine(folder, "model.onnx")), tokenizer, labels);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or ArgumentException or InvalidOperationException or JsonException or FormatException)
        {
            logger.LogError(ex, "No topic tags: the model in {Folder} could not be loaded.", folder);
            return null;
        }
    }

    public void Dispose() => _model?.Dispose();
}

/// <summary>Where entailment and contradiction are among the outputs of an NLI model, from its <c>labels.json</c>.</summary>
public sealed record NliLabels(int Count, int Entailment, int Contradiction)
{
    /// <summary>Reads a JSON list of label names, such as <c>["entailment", "neutral", "contradiction"]</c>.</summary>
    public static NliLabels Parse(string json)
    {
        var names = JsonSerializer.Deserialize<List<string>>(json) ?? [];
        var entailment = names.FindIndex(n => n.Equals("entailment", StringComparison.OrdinalIgnoreCase));
        var contradiction = names.FindIndex(n => n.Equals("contradiction", StringComparison.OrdinalIgnoreCase));
        return entailment < 0 || contradiction < 0
            ? throw new FormatException($"labels.json needs \"entailment\" and \"contradiction\", it has {string.Join(", ", names)}.")
            : new NliLabels(names.Count, entailment, contradiction);
    }
}
