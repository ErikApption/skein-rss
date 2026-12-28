namespace SkeinRss.Options;

public class TaggingOptions
{
    public const string SectionName = "Tagging";

    /// <summary>Turns tagging off. Without the model files the app runs without tags either way.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Folder with the stage 1 classifier (<c>model.onnx</c>, <c>vocab.txt</c>), made by <c>tools/export_tagger_model.py</c>.
    /// A relative path is relative to the content root: the project folder under <c>dotnet run</c>, the app folder in Docker.
    /// </summary>
    public string ModelPath { get; set; } = "models/ag-news";

    /// <summary>Folder with the zero-shot topic model (<c>model.onnx</c>, <c>spm.model</c>, <c>labels.json</c>).</summary>
    public string TopicModelPath { get; set; } = "models/deberta-nli";

    /// <summary>Folder with the place model (<c>model.onnx</c>, <c>vocab.txt</c>, <c>labels.json</c>).</summary>
    public string PlaceModelPath { get; set; } = "models/ner";

    /// <summary>
    /// The coarse class for each output of the stage 1 model, in order. The default is the class order of the AG News
    /// dataset that textattack/distilbert-base-uncased-ag-news was trained on. Topic <c>parent</c> values refer to these.
    /// </summary>
    public List<string> Labels { get; set; } = ["World", "Sports", "Business", "Sci/Tech"];

    /// <summary>A topics file in the format of the built-in <c>topics.json</c>. Unset uses the built-in list.</summary>
    public string? TopicsPath { get; set; }

    /// <summary>How sure the topic model must be (0 to 1) before a topic becomes a tag.</summary>
    public double TopicThreshold { get; set; } = 0.7;

    public int MaxTopics { get; set; } = 3;

    public int MaxPlaces { get; set; } = 3;

    /// <summary>The longest text a model reads, in tokens. A title and the start of a summary fit in far less than the models' 512.</summary>
    public int MaxTokens { get; set; } = 128;

    /// <summary>How many texts go through a model in one call.</summary>
    public int BatchSize { get; set; } = 16;

    /// <summary>How many items the background worker tags in one run, newest first.</summary>
    public int MaxItemsPerRun { get; set; } = 25;

    /// <summary>An item that failed to be tagged this many times is left untagged.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>How often the worker looks for untagged items, besides when a refresh brings new ones.</summary>
    public TimeSpan WorkerInterval { get; set; } = TimeSpan.FromMinutes(1);
}
