using Uno.Extensions;
using Uno.Extensions.Authentication;

namespace RssSmartfeed.Services.Auth;

/// <summary>
/// TEMPORARY stand-in for the OIDC authentication service. Always reports an authenticated user
/// so the app skips the login page until the backend is ready.
/// </summary>
public sealed class BypassAuthenticationService : IAuthenticationService
{
    public string[] Providers { get; } = [];

    // Never raised: the bypass user can't be logged out.
    public event EventHandler? LoggedOut { add { } remove { } }

    public ValueTask<bool> LoginAsync(IDispatcher? dispatcher, IDictionary<string, string>? credentials = null, string? provider = null, CancellationToken? cancellationToken = null) => ValueTask.FromResult(true);

    public ValueTask<bool> RefreshAsync(CancellationToken? cancellationToken = null) => ValueTask.FromResult(true);

    public ValueTask<bool> LogoutAsync(IDispatcher? dispatcher, CancellationToken? cancellationToken = null) => ValueTask.FromResult(true);

    public ValueTask<bool> IsAuthenticated(CancellationToken? cancellationToken = null) => ValueTask.FromResult(true);
}
