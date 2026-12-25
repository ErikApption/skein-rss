using SkeinRss.Services.Analytics;

namespace SkeinRss.Reader;

public static class ReaderServiceCollectionExtensions
{
    /// <summary>Registers what the web UI needs. Everything is scoped, so each browser circuit has its own state.</summary>
    public static IServiceCollection AddReader(this IServiceCollection services)
    {
        services.AddScoped<CurrentUser>();
        services.AddScoped<ReaderStateStorage>();
        services.AddScoped<IReaderService, ReaderService>();
        services.AddScoped<IInteractionRecorder, InteractionRecorder>();
        return services;
    }
}
