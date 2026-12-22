#if WINDOWS
using System.Diagnostics;
using System.Net;
using System.Text;
using Duende.IdentityModel.OidcClient.Browser;

namespace SkeinRss.Services.Auth;

/// <summary>
/// Sign-in browser for the WinAppSDK head. Uno's default uses WinUIEx's WebAuthenticator, which only
/// works in a packaged app. This one opens the system browser and receives the redirect on a localhost
/// listener, so it works packaged and unpackaged. The redirect URI must be registered on the server.
/// </summary>
public sealed class LoopbackBrowser(ILogger<LoopbackBrowser> logger) : IBrowser
{
    public async Task<BrowserResult> InvokeAsync(BrowserOptions options, CancellationToken cancellationToken = default)
    {
        var redirect = new Uri(options.EndUrl);
        using var listener = new HttpListener();
        listener.Prefixes.Add($"{redirect.Scheme}://{redirect.Authority}/");

        try
        {
            listener.Start();
        }
        catch (HttpListenerException ex)
        {
            logger.LogWarning(ex, "Could not listen on {Redirect} for the sign-in redirect", redirect);
            return Fail($"Could not listen on {redirect.Authority}: {ex.Message}");
        }

        try
        {
            Process.Start(new ProcessStartInfo(options.StartUrl) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(ex, "Could not open the system browser for sign-in");
            return Fail($"Could not open the browser: {ex.Message}");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(options.Timeout);

        while (true)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                return new BrowserResult
                {
                    ResultType = cancellationToken.IsCancellationRequested ? BrowserResultType.UserCancel : BrowserResultType.Timeout,
                };
            }

            // Browsers also ask for /favicon.ico and similar. Only the redirect path ends the flow.
            if (context.Request.Url is not { } url
                || !string.Equals(url.AbsolutePath, redirect.AbsolutePath, StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = 404;
                context.Response.Close();
                continue;
            }

            await RespondAsync(context.Response);
            return new BrowserResult { ResultType = BrowserResultType.Success, Response = url.AbsoluteUri };
        }
    }

    private static BrowserResult Fail(string error) =>
        new() { ResultType = BrowserResultType.UnknownError, Error = error };

    private static async Task RespondAsync(HttpListenerResponse response)
    {
        var body = Encoding.UTF8.GetBytes(
            "<!doctype html><html><head><meta charset=\"utf-8\"><title>Skein RSS</title></head>" +
            "<body style=\"font-family:sans-serif;margin:3em\"><p>You can close this tab and return to Skein RSS.</p></body></html>");
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = body.Length;
        await response.OutputStream.WriteAsync(body);
        response.Close();
    }
}
#endif
