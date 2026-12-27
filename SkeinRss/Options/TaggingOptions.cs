namespace SkeinRss.Options;

public class TaggingOptions
{
    public const string SectionName = "Tagging";

    /// <summary>Turns tagging off. Without the model files the app runs without tags either way.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Folder with <c>model.onnx</c> and <c>vocab.txt</c>, made by <c>tools/export_tagger_model.py</c>.
    /// A relative path is relative to the content root: the project folder under <c>dotnet run</c>, the app folder in Docker.
    /// </summary>
    public string ModelPath { get; set; } = "models/ag-news";

    /// <summary>
    /// The tag for each output of the model, in order. The default is the class order of the AG News dataset
    /// that textattack/distilbert-base-uncased-ag-news was trained on.
    /// </summary>
    public List<string> Labels { get; set; } = ["World", "Sports", "Business", "Sci/Tech"];

    /// <summary>The longest text the model reads, in tokens. The model's limit is 512. A title and the start of a summary fit in far less.</summary>
    public int MaxTokens { get; set; } = 128;

    /// <summary>How many articles go through the model in one call.</summary>
    public int BatchSize { get; set; } = 16;
}
