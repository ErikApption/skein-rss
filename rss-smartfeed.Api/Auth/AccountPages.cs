using System.Net;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using RssSmartfeed.Api.Data;

namespace RssSmartfeed.Api.Auth;

/// <summary>The sign-in and registration pages shown in the browser during the OIDC redirect.</summary>
public static class AccountPages
{
    public static void MapAccountPages(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/account").AllowAnonymous();

        group.MapGet("/login", (HttpContext http, IAntiforgery antiforgery, IOptions<AuthOptions> auth, string? returnUrl) =>
            Page(http, antiforgery, "Sign in", LoginForm(returnUrl, auth.Value.AllowRegistration, null, "")));

        group.MapPost("/login", async (HttpContext http, IAntiforgery antiforgery, IOptions<AuthOptions> auth,
            SignInManager<AppUser> signIn, UserManager<AppUser> users) =>
        {
            if (!await IsValidAsync(antiforgery, http))
            {
                return Results.BadRequest("The form has expired. Go back and try again.");
            }

            var form = await http.Request.ReadFormAsync();
            string email = form["email"].ToString().Trim(), password = form["password"].ToString(), returnUrl = form["returnUrl"].ToString();

            var user = await users.FindByEmailAsync(email);
            var result = user is null
                ? Microsoft.AspNetCore.Identity.SignInResult.Failed
                : await signIn.PasswordSignInAsync(user, password, isPersistent: true, lockoutOnFailure: true);

            if (result.Succeeded)
            {
                return Results.Redirect(IsLocal(returnUrl) ? returnUrl : "/");
            }

            var error = result.IsLockedOut ? "This account is temporarily locked. Try again later." : "Wrong email or password.";
            return Page(http, antiforgery, "Sign in", LoginForm(returnUrl, auth.Value.AllowRegistration, error, email), StatusCodes.Status400BadRequest);
        });

        group.MapGet("/register", (HttpContext http, IAntiforgery antiforgery, IOptions<AuthOptions> auth, string? returnUrl) =>
            auth.Value.AllowRegistration
                ? Page(http, antiforgery, "Create account", RegisterForm(returnUrl, null, ""))
                : Results.NotFound());

        group.MapPost("/register", async (HttpContext http, IAntiforgery antiforgery, IOptions<AuthOptions> auth,
            SignInManager<AppUser> signIn, UserManager<AppUser> users) =>
        {
            if (!auth.Value.AllowRegistration)
            {
                return Results.NotFound();
            }

            if (!await IsValidAsync(antiforgery, http))
            {
                return Results.BadRequest("The form has expired. Go back and try again.");
            }

            var form = await http.Request.ReadFormAsync();
            string email = form["email"].ToString().Trim(), password = form["password"].ToString(), returnUrl = form["returnUrl"].ToString();

            var user = new AppUser { UserName = email, Email = email };
            var result = await users.CreateAsync(user, password);
            if (!result.Succeeded)
            {
                var message = string.Join(" ", result.Errors.Select(e => e.Description));
                return Page(http, antiforgery, "Create account", RegisterForm(returnUrl, message, email), StatusCodes.Status400BadRequest);
            }

            await signIn.SignInAsync(user, isPersistent: true);
            return Results.Redirect(IsLocal(returnUrl) ? returnUrl : "/");
        });
    }

    private static async Task<bool> IsValidAsync(IAntiforgery antiforgery, HttpContext http)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    private static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));

    private static string LoginForm(string? returnUrl, bool allowRegistration, string? error, string email)
    {
        var register = allowRegistration
            ? $"<p class=\"alt\">No account? <a href=\"/account/register?returnUrl={Uri.EscapeDataString(returnUrl ?? "/")}\">Create one</a></p>"
            : "";
        return Form("/account/login", "Sign in", returnUrl, error, email, "current-password") + register;
    }

    private static string RegisterForm(string? returnUrl, string? error, string email) =>
        Form("/account/register", "Create account", returnUrl, error, email, "new-password")
        + $"<p class=\"alt\">Already registered? <a href=\"/account/login?returnUrl={Uri.EscapeDataString(returnUrl ?? "/")}\">Sign in</a></p>";

    private static string Form(string action, string button, string? returnUrl, string? error, string email, string passwordAutocomplete)
    {
        var enc = HtmlEncoder;
        var sb = new StringBuilder();
        if (error is not null)
        {
            sb.Append($"<p class=\"error\" role=\"alert\">{enc.Encode(error)}</p>");
        }

        sb.Append($"""
            <form method="post" action="{action}">
              <!--TOKEN-->
              <input type="hidden" name="returnUrl" value="{enc.Encode(returnUrl ?? "/")}">
              <label>Email<input type="email" name="email" value="{enc.Encode(email)}" autocomplete="username" required autofocus></label>
              <label>Password<input type="password" name="password" autocomplete="{passwordAutocomplete}" required></label>
              <button type="submit">{button}</button>
            </form>
            """);
        return sb.ToString();
    }

    private static readonly System.Text.Encodings.Web.HtmlEncoder HtmlEncoder = System.Text.Encodings.Web.HtmlEncoder.Default;

    private static IResult Page(HttpContext http, IAntiforgery antiforgery, string title, string body, int status = 200)
    {
        var tokens = antiforgery.GetAndStoreTokens(http);
        var token = $"<input type=\"hidden\" name=\"{tokens.FormFieldName}\" value=\"{HtmlEncoder.Encode(tokens.RequestToken ?? "")}\">";
        var html = $$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <title>{{title}} - RSS SmartFeed</title>
              <style>
                body { font-family: system-ui, sans-serif; background: #f3f3f3; color: #202020; display: grid; place-items: center; min-height: 100vh; margin: 0; }
                main { background: #fff; padding: 2rem; border-radius: 10px; width: min(360px, 90vw); box-shadow: 0 2px 12px rgba(0,0,0,.12); }
                h1 { font-size: 1.3rem; margin: 0 0 1rem; }
                label { display: block; font-size: .85rem; margin-bottom: .9rem; }
                input[type=email], input[type=password] { display: block; width: 100%; box-sizing: border-box; padding: .55rem; margin-top: .25rem; border: 1px solid #bbb; border-radius: 6px; font-size: 1rem; }
                button { width: 100%; padding: .65rem; border: 0; border-radius: 6px; background: #0f6cbd; color: #fff; font-size: 1rem; cursor: pointer; }
                .error { background: #fde7e9; color: #a4262c; padding: .5rem .7rem; border-radius: 6px; font-size: .9rem; }
                .alt { font-size: .85rem; text-align: center; margin-top: 1rem; }
                @media (prefers-color-scheme: dark) { body { background: #202020; color: #f3f3f3; } main { background: #2b2b2b; } input { background: #1f1f1f; color: inherit; border-color: #555; } }
              </style>
            </head>
            <body>
              <main>
                <h1>{{title}}</h1>
                {{body.Replace("<!--TOKEN-->", token)}}
              </main>
            </body>
            </html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status);
    }
}
