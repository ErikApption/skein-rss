using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace SkeinRss.Services.Tagging;

/// <summary>
/// Lets one model run at a time, across all tagging models. Each run already uses several cores, and running models
/// side by side would only make them compete with each other and with the web requests.
/// </summary>
public sealed class InferenceGate
{
    private readonly object _lock = new();

    public T Run<T>(Func<T> run)
    {
        lock (_lock)
        {
            return run();
        }
    }
}

/// <summary>A model that loads on first use, once. A failed load stays failed (null): the loader logs why.</summary>
internal sealed class LazyModel<T>(Func<T?> load) : IDisposable where T : class, IDisposable
{
    private readonly Lazy<T?> _value = new(load, LazyThreadSafetyMode.ExecutionAndPublication);

    public T? Value => _value.Value;

    public void Dispose()
    {
        if (_value.IsValueCreated)
        {
            _value.Value?.Dispose();
        }
    }
}

/// <summary>Helpers shared by the ONNX models: finding their files, creating sessions, and shaping input.</summary>
internal static class OnnxModels
{
    /// <summary>The folder of a model, or null (with one warning) when a required file is missing.</summary>
    public static string? FindFolder(string configured, string contentRoot, IReadOnlyList<string> files, string what, ILogger logger)
    {
        var folder = Path.GetFullPath(configured, contentRoot);
        var missing = files.Where(f => !File.Exists(Path.Combine(folder, f))).ToList();
        if (missing.Count == 0)
        {
            return folder;
        }
        logger.LogWarning(
            "No {What}: {Missing} missing in {Folder}. Run tools/export_tagger_model.py to make the model files.",
            what, string.Join(", ", missing), folder);
        return null;
    }

    /// <summary>A CPU session that leaves half the cores to the web app.</summary>
    public static InferenceSession CreateSession(string modelFile)
    {
        using var options = new Microsoft.ML.OnnxRuntime.SessionOptions
        {
            IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2),
            InterOpNumThreads = 1,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
        };
        return new InferenceSession(modelFile, options);
    }

    /// <summary>The rows as one rectangle, the short rows filled up to the longest with <paramref name="padding"/>.</summary>
    public static DenseTensor<long> ToTensor(IReadOnlyList<IReadOnlyList<long>> rows, long padding)
    {
        var width = rows.Max(r => r.Count);
        return new DenseTensor<long>(
            rows.SelectMany(r => r.Concat(Enumerable.Repeat(padding, width - r.Count))).ToArray(),
            [rows.Count, width]);
    }

    /// <summary>1 for each real token, 0 for padding.</summary>
    public static DenseTensor<long> MaskFor(IReadOnlyList<IReadOnlyList<long>> rows) =>
        ToTensor([.. rows.Select(r => (IReadOnlyList<long>)[.. r.Select(_ => 1L)])], 0);

    /// <summary>Runs the session on token ids and returns the first output as a flat array, with its shape.</summary>
    public static (float[] Values, int[] Shape) Run(InferenceSession session, IReadOnlyList<IReadOnlyList<long>> rows, long padding)
    {
        var inputs = new[]
        {
            NamedOnnxValue.CreateFromTensor("input_ids", ToTensor(rows, padding)),
            NamedOnnxValue.CreateFromTensor("attention_mask", MaskFor(rows)),
        };
        using var results = session.Run(inputs);
        var tensor = results.First().AsTensor<float>();
        return (tensor.ToArray(), tensor.Dimensions.ToArray());
    }
}
