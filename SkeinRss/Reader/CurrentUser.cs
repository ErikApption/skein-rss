using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace SkeinRss.Reader;

/// <summary>The signed-in user of the current circuit.</summary>
#pragma warning disable BL0013 // Sign-in uses a cookie set before the circuit starts, so the user never changes during a circuit.
public sealed class CurrentUser(AuthenticationStateProvider provider)
{
    public async Task<ClaimsPrincipal> GetPrincipalAsync() => (await provider.GetAuthenticationStateAsync()).User;

    /// <summary>The Identity id of the user. All subscriptions and categories are scoped by it.</summary>
    public async Task<string> RequireIdAsync()
    {
        var user = await GetPrincipalAsync();
        return user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new ReaderException("You are not signed in.");
    }

    public async Task<string?> GetEmailAsync()
    {
        var user = await GetPrincipalAsync();
        return user.FindFirstValue(ClaimTypes.Email)
            ?? user.Identity?.Name;
    }
}
#pragma warning restore BL0013