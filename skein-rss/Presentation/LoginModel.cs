using SkeinRss.Services.Server;
using Uno.Extensions.Authentication;

namespace SkeinRss.Presentation;

public partial record LoginModel(IDispatcher Dispatcher, INavigator Navigator, IAuthenticationService Authentication)
{
    public string Title { get; } = "Sign in";

    /// <summary>The API server. Editable so the same build works against any deployment.</summary>
    public IState<string> ServerAddress => State.Value(this, () => ServerLocation.Current);

    public IState<string> Message => State.Value(this, () => "");

    public async ValueTask Login(CancellationToken token)
    {
        var entered = ServerUrl.Normalize(await ServerAddress);
        if (entered is null)
        {
            await Message.Update(_ => "Enter the server as host:port, or as a full http(s) address.", token);
            return;
        }

        if (!string.Equals(entered, ServerLocation.Current, StringComparison.OrdinalIgnoreCase))
        {
            // The sign-in settings are fixed when the app starts, so a new server needs a restart.
            ServerLocation.Save(entered);
            await Message.Update(_ => $"Saved {entered}. The app restarts to connect to it.", token);
            await Task.Delay(1500, token);
            AppRestart.Request();
            return;
        }

        try
        {
            if (await Authentication.LoginAsync(Dispatcher))
            {
                await Dispatcher.NavigateOnUi(() => Navigator.NavigateViewModelAsync<MainModel>(this, qualifier: Qualifiers.ClearBackStack), token);
            }
            else
            {
                await Message.Update(_ => "Sign-in was cancelled or failed.", token);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            await Message.Update(_ => $"Could not reach {entered}. Check the address and that the server is running.", token);
        }
        catch (Exception ex)
        {
            // MVUX commands swallow unhandled exceptions, which makes the button look dead. Show it instead.
            System.Diagnostics.Debug.WriteLine($"Sign-in failed: {ex}");
            await Message.Update(_ => $"Sign-in failed: {ex.GetType().Name}: {ex.Message}", token);
        }
    }
}

public static class AppRestart
{
    /// <summary>Reloads the page in the browser. Elsewhere the app closes and the user starts it again.</summary>
    public static void Request()
    {
#if __WASM__
        Uno.Foundation.WebAssemblyRuntime.InvokeJS("location.reload()");
#else
        Application.Current.Exit();
#endif
    }
}
