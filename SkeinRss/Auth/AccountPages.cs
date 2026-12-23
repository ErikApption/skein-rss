using System.Net;
using System.Text;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;
using ShadCn.Blazor.Components.Button;
using SkeinRss.Data;

namespace SkeinRss.Auth;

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

        // A link in the web UI. Browsers label the request origin (Sec-Fetch-Site), which a web page cannot forge.
        // Same-origin and typed-in requests sign out right away. Anything else has to confirm with a form.
        group.MapGet("/logout", async (HttpContext http, IAntiforgery antiforgery, SignInManager<AppUser> signIn) =>
        {
            var site = http.Request.Headers["Sec-Fetch-Site"].ToString();
            if (site is "same-origin" or "none")
            {
                await signIn.SignOutAsync();
                return Results.Redirect("/account/login");
            }

            return Page(http, antiforgery, "Sign out", LogoutForm());
        });

        group.MapPost("/logout", async (HttpContext http, IAntiforgery antiforgery, SignInManager<AppUser> signIn) =>
        {
            if (!await IsValidAsync(antiforgery, http))
            {
                return Results.BadRequest("The form has expired. Go back and try again.");
            }

            await signIn.SignOutAsync();
            return Results.Redirect("/account/login");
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
              <label>Email<input class="{InputClasses}" type="email" name="email" value="{enc.Encode(email)}" autocomplete="username" required autofocus></label>
              <label>Password<input class="{InputClasses}" type="password" name="password" autocomplete="{passwordAutocomplete}" required></label>
              <button class="{SubmitClasses}" type="submit">{button}</button>
            </form>
            """);
        return sb.ToString();
    }

    private static readonly System.Text.Encodings.Web.HtmlEncoder HtmlEncoder = System.Text.Encodings.Web.HtmlEncoder.Default;

    // The same classes the ShadCn Input and Button components use, so these pages match the web UI.
    private const string InputClasses =
        "flex h-10 w-full rounded-md bg-background px-3 py-1.5 text-sm outline-1 -outline-offset-1 outline-input " +
        "placeholder:text-muted-foreground focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-ring";

    private static readonly string SubmitClasses = ButtonVariants.GetClasses(ButtonVariant.Default, ButtonSize.Default, "w-full");

    private static string LogoutForm() =>
        $"""
        <form method="post" action="/account/logout">
          <!--TOKEN-->
          <button class="{SubmitClasses}" type="submit">Sign out</button>
        </form>
        """;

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
              <title>{{title}} - Skein RSS</title>
              <script src="/theme.js"></script>
              <link rel="stylesheet" href="/_content/ShadCn.Blazor.Theme.Default/theme.css">
              <link rel="stylesheet" href="/app.css">
            </head>
            <body>
              <div class="auth-page">
                <main class="auth-card rounded-lg border bg-card text-card-foreground shadow-sm">
                  <h1>{{title}}</h1>
                  {{body.Replace("<!--TOKEN-->", token)}}
                </main>
              </div>
            </body>
            </html>
            """;
        return Results.Content(html, "text/html; charset=utf-8", Encoding.UTF8, status);
    }
}
