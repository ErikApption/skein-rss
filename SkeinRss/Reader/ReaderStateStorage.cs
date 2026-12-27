using Microsoft.JSInterop;

namespace SkeinRss.Reader;

/// <summary>
/// The reading state of the signed-in user for this circuit: loaded from the server, and refreshed when another
/// device changes it. Also the browser's time zone, which only the browser knows.
/// </summary>
public sealed class ReaderStateStorage(IJSRuntime js, CurrentUser user, IReaderStateStore store)
{
    /// <summary>Where older versions kept the state, one entry per user. It is moved to the server once.</summary>
    private const string LegacyKeyPrefix = "skein-reader-";

    private readonly SemaphoreSlim _loading = new(1, 1);
    private bool _loaded;

    public ReaderState State { get; } = new();

    /// <summary>The browser's time zone, for day headers. Falls back to UTC when it is unknown.</summary>
    public TimeZoneInfo TimeZone { get; private set; } = TimeZoneInfo.Utc;

    public bool IsLoaded => _loaded;

    /// <summary>Loads the state once. Needs a connected circuit because it uses JS interop.</summary>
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

            var userId = await user.RequireIdAsync();
            await MoveBrowserStateToServerAsync(userId);
            State.Replace(await store.LoadAsync(userId, CancellationToken.None));
            TimeZone = await ReadTimeZoneAsync();
            _loaded = true;
        }
        finally
        {
            _loading.Release();
        }
    }

    /// <summary>Loads the state again, because another device changed it. Does nothing before the first load.</summary>
    public async Task RefreshAsync()
    {
        if (!_loaded)
        {
            return;
        }

        State.Replace(await store.LoadAsync(await user.RequireIdAsync(), CancellationToken.None));
    }

    /// <summary>Older versions kept the state in localStorage. Hand it to the server, then remove it from the browser.</summary>
    private async Task MoveBrowserStateToServerAsync(string userId)
    {
        var key = LegacyKeyPrefix + userId;
        try
        {
            var json = await js.InvokeAsync<string?>("localStorage.getItem", key);
            if (string.IsNullOrWhiteSpace(json))
            {
                return;
            }

            var legacy = new ReaderState();
            legacy.Load(json);
            await store.ImportAsync(userId, legacy.ToSnapshot(), CancellationToken.None);
            await js.InvokeVoidAsync("localStorage.removeItem", key);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException)
        {
            // Storage is blocked or the circuit is gone. The server state is used as it is.
        }
    }

    private async Task<TimeZoneInfo> ReadTimeZoneAsync()
    {
        try
        {
            var zone = await js.InvokeAsync<string?>("skein.timeZone");
            return string.IsNullOrEmpty(zone) ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(zone);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException or JSException or JSDisconnectedException)
        {
            return TimeZoneInfo.Utc;
        }
    }
}