using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.Tokenizers;
using SkeinRss.Options;

namespace SkeinRss.Services.Tagging;

/// <summary>Finds the places a text mentions.</summary>
public interface IPlaceExtractor
{
    bool IsAvailable { get; }

    /// <summary>
    /// The places, cleaned up with <see cref="PlaceNames"/>: each once, the most mentioned first, then by first mention.
    /// Empty when the model is not available. A failed run throws.
    /// </summary>
    IReadOnlyList<string> Extract(string text);
}

/// <summary>One token of the NER model's output: where it is in the text, and the label it got.</summary>
internal sealed record NerToken(string Value, string Label, int Start, int End);

/// <summary>
/// Places with dslim/bert-base-NER, a cased BERT for named entities, run through ONNX Runtime on the CPU.
/// Only locations (B-LOC, I-LOC) are kept. People, organizations and other names are ignored.
/// </summary>
public sealed class OnnxPlaceExtractor(
    IOptions<TaggingOptions> options,
    IHostEnvironment environment,
    InferenceGate gate,
    PlaceNames names,
    ILogger<OnnxPlaceExtractor> logger) : IPlaceExtractor, IDisposable
{
    private const string BeginLocation = "B-LOC";
    private const string InsideLocation = "I-LOC";

    private readonly TaggingOptions _options = options.Value;
    private LazyModel<Loaded>? _model;

    private sealed record Loaded(InferenceSession Session, BertTokenizer Tokenizer, IReadOnlyList<string> Labels) : IDisposable
    {
        public void Dispose() => Session.Dispose();
    }

    // Built on first use (it cannot be a field initializer, which may not call Load). Building it does not load the model.
    private Loaded? Model => LazyInitializer.EnsureInitialized(ref _model, () => new LazyModel<Loaded>(Load)).Value;

    public bool IsAvailable => Model is not null;

    public IReadOnlyList<string> Extract(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || Model is not { } model)
        {
            return [];
        }
        // EncodeToTokens gives the words only. The model reads them between [CLS] and [SEP], as it was trained.
        var tokens = model.Tokenizer.EncodeToTokens(text, out var normalized).Take(Math.Max(1, _options.MaxTokens - 2)).ToList();
        IReadOnlyList<long> ids = [model.Tokenizer.ClassificationTokenId, .. tokens.Select(t => (long)t.Id), model.Tokenizer.SeparatorTokenId];
        var (logits, _) = gate.Run(() => OnnxModels.Run(model.Session, [ids], padding: 0));
        var labelled = tokens
            .Zip(logits.Chunk(model.Labels.Count).Skip(1), (token, row) => new NerToken(
                token.Value,
                model.Labels[Array.IndexOf(row, row.Max())],
                token.Offset.Start.Value,
                token.Offset.End.Value))
            .ToList();
        return names.Rank(Locations(labelled, normalized ?? text), _options.MaxPlaces);
    }


    /// <summary>
    /// The location names, as written in the text, in order. A name starts at a B-LOC or I-LOC token and takes the
    /// following I-LOC tokens and the word pieces (##) of its words. Word pieces follow the label of their word's first
    /// piece, so "Pro ##test ##s" is one word whatever its later pieces were labelled.
    /// </summary>
    internal static IReadOnlyList<string> Locations(IReadOnlyList<NerToken> tokens, string text) =>
        tokens
            .Where(t => t.End > t.Start)
            .Aggregate(new SpanBuilder(), (spans, token) => spans.Add(token))
            .Spans
            .Select(s => text[s.Start..s.End].Trim())
            .Where(s => s.Length > 0)
            .ToList();

    /// <summary>The location spans found so far, and whether the last token was inside one.</summary>
    private sealed class SpanBuilder
    {
        private bool _inside;
        private bool _inLocationWord;

        public List<(int Start, int End)> Spans { get; } = [];

        public SpanBuilder Add(NerToken token)
        {
            var piece = token.Value.StartsWith("##", StringComparison.Ordinal);
            var location = token.Label is BeginLocation or InsideLocation;
            if (piece)
            {
                // A word piece belongs to its word: it extends a location word and is ignored otherwise.
                if (_inLocationWord)
                {
                    Extend(token);
                }
                return this;
            }
            if (_inside && token.Label == InsideLocation)
            {
                Extend(token);
            }
            else if (location)
            {
                Spans.Add((token.Start, token.End));
            }
            _inside = location;
            _inLocationWord = location;
            return this;
        }

        private void Extend(NerToken token) => Spans[^1] = (Spans[^1].Start, token.End);
    }

    /// <summary>The model is cased: "Turkey" the country and "turkey" the bird are different words to it.</summary>
    internal static BertTokenizer CreateTokenizer(Stream vocab) =>
        BertTokenizer.Create(vocab, new BertOptions { LowerCaseBeforeTokenization = false });

    private Loaded? Load()
    {
        if (!_options.Enabled
            || OnnxModels.FindFolder(_options.PlaceModelPath, environment.ContentRootPath, ["model.onnx", "vocab.txt", "labels.json"], "place tags", logger) is not { } folder)
        {
            return null;
        }
        try
        {
            var labels = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path.Combine(folder, "labels.json")))
                ?? throw new FormatException("labels.json is empty.");
            using var vocab = File.OpenRead(Path.Combine(folder, "vocab.txt"));
            var tokenizer = CreateTokenizer(vocab);
            return new Loaded(OnnxModels.CreateSession(Path.Combine(folder, "model.onnx")), tokenizer, labels);
        }
        catch (Exception ex) when (ex is OnnxRuntimeException or IOException or ArgumentException or InvalidOperationException or JsonException or FormatException)
        {
            logger.LogError(ex, "No place tags: the model in {Folder} could not be loaded.", folder);
            return null;
        }
    }

    public void Dispose() => _model?.Dispose();
}
