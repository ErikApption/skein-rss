namespace SkeinRss.Services.Tagging;

public static class TaggingServiceCollectionExtensions
{
    /// <summary>The tagging models, the pipeline, the queue and its background worker.</summary>
    public static IServiceCollection AddTagging(this IServiceCollection services)
    {
        services.AddSingleton<InferenceGate>();
        services.AddSingleton<PlaceNames>();
        services.AddSingleton<ITopicCatalog, TopicCatalog>();
        services.AddSingleton<IArticleTagger, OnnxArticleTagger>();
        services.AddSingleton<IZeroShotScorer, OnnxZeroShotScorer>();
        services.AddSingleton<IPlaceExtractor, OnnxPlaceExtractor>();
        services.AddSingleton<IArticleTagService, ArticleTagService>();
        services.AddSingleton<ITaggingSignal, TaggingSignal>();
        services.AddSingleton<ITaggingRunner, TaggingRunner>();
        services.AddScoped<TagStore>();
        services.AddHostedService<TaggingWorker>();
        return services;
    }
}
