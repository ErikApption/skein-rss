namespace RssSmartfeed.Services.Api;

/// <summary>Raised when the access token was rejected and could not be refreshed. The user must sign in again.</summary>
public sealed class SessionExpiredException : Exception
{
    public SessionExpiredException() : base("The session has expired. Sign in again.") { }
}

/// <summary>Raised for failures the user can act on, such as an unreachable server or a rejected feed URL.</summary>
public sealed class ApiException(string message, Exception? inner = null) : Exception(message, inner);

public interface IRssApi
{
    Task<IImmutableList<SearchHit>> SearchAsync(string query, CancellationToken ct);
    Task<FollowedSource> FollowAsync(string url, IEnumerable<string> topics, CancellationToken ct);
    Task<IImmutableList<FollowedSource>> ListAsync(CancellationToken ct);
    Task UnfollowAsync(long subscriptionId, CancellationToken ct);
    Task<FollowedSource> SetCategoryAsync(long subscriptionId, string categoryName, CancellationToken ct);
    Task<UpdatesResult> GetUpdatesAsync(int days, CancellationToken ct);
}

