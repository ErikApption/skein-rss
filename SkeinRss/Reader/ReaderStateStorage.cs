using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;

namespace SkeinRss.Reader;

/// <summary>The signed-in user of the current circuit.</summary>
#pragma warning disable BL0013 // Sign-in uses a cookie set before the circuit starts, so the user never changes during a circuit.
public sealed class CurrentUser(AuthenticationStateProvider provider)
{
    public async Task<ClaimsPrincipal> GetPrincipalAsync() => (await provider.GetAuthenticationStateAsync()).User;

    /// <summary>The OpenID Connect subject of the user. The same value the gRPC API uses to scope data.</summary>
    public async Task<string> RequireIdAsync()
    {
        var user = await GetPrincipalAsync();
        return user.FindFirstValue(OpenIddict.Abstractions.OpenIddictConstants.Claims.Subject)
            ?? user.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? throw new ReaderException("You are not signed in.");
    }

    public async Task<string?> GetEmailAsync()
    {
        var user = await GetPrincipalAsync();
        return user.FindFirstValue(OpenIddict.Abstractions.OpenIddictConstants.Claims.Email)
            ?? user.FindFirstValue(ClaimTypes.Email)
            ?? user.Identity?.Name;
    }
}
#pragma warning restore BL0013

/// <summary>Keeps <see cref="ReaderState"/> in the browser's localStorage, one entry per user.</summary>
public sealed class ReaderStateStorage(IJSRuntime js, CurrentUser user)
{
    private readonly SemaphoreSlim _loading = new(1, 1);
    private bool _loaded;
    private string _key = "";

    public ReaderState State { get; } = new();

    /// <summary>The browser's time zone, for day headers. Falls back to UTC when it is unknown.</summary>
    public TimeZoneInfo TimeZone { get; private set; } = TimeZoneInfo.Utc;

    /// <summary>Loads the stored state once. Needs a connected circuit because it uses JS interop.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (_loaded)
        {
            return;
        }

        await _loading.WaitAsync();
        try
        {
            if (_loaded)
            {
                return;
            }

            _key = "skein-reader-" + await user.RequireIdAsync();
            try
            {
                State.Load(await js.InvokeAsync<string?>("localStorage.getItem", _key));
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException)
            {
                // Storage is blocked or the circuit is gone. Start empty.
            }

            try
            {
                var zone = await js.InvokeAsync<string?>("skein.timeZone");
                if (!string.IsNullOrEmpty(zone))
                {
                    TimeZone = TimeZoneInfo.FindSystemTimeZoneById(zone);
                }
            }
            catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or JSException or JSDisconnectedException)
            {
                // Keep UTC.
            }

            _loaded = true;
        }
        finally
        {
            _loading.Release();
        }
    }

    public async Task SaveAsync()
    {
        await EnsureLoadedAsync();
        try
        {
            await js.InvokeVoidAsync("localStorage.setItem", _key, State.ToJson());
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // Storage is full, blocked, or the circuit is gone. The state stays in memory for this session.
        }
    }
}
