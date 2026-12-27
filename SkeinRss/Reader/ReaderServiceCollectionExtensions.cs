using Microsoft.AspNetCore.Components.Server.Circuits;

namespace SkeinRss.Reader;

public static class ReaderServiceCollectionExtensions
{
    /// <summary>
    /// Registers what the web UI needs. The reader and its state are scoped, so each browser circuit has its own copy.
    /// The state store and the change notifier are singletons: they connect the circuits of one user.
    /// </summary>
    public static IServiceCollection AddReader(this IServiceCollection services)
    {
        services.AddSingleton<IUserChangeNotifier, UserChangeNotifier>();
        services.AddSingleton<IReaderStateStore, ReaderStateStore>();
        services.AddScoped<CurrentUser>();
        services.AddScoped<ReaderStateStorage>();
        services.AddScoped<IReaderService, ReaderService>();
        services.AddScoped<CircuitHandler, ReaderCircuitHandler>();
        return services;
    }
}

/// <summary>
/// A device that was asleep or offline missed the changes other devices made. When its connection comes back,
/// it asks the server for the state again.
/// </summary>
public sealed class ReaderCircuitHandler(IReaderService reader, ILogger<ReaderCircuitHandler> logger) : CircuitHandler
{
    public override async Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        try
        {
            await reader.RefreshStateAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not refresh the reading state after reconnecting.");
        }
    }
}