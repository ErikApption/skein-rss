using Microsoft.AspNetCore.Identity;
using SkeinRss.Data;

namespace SkeinRss.Auth;

/// <summary>
/// Development only: signs every request in as the account named by <see cref="AuthOptions.DevSignInEmail"/>, so a
/// local copy of a real database can be used without typing a password. The account pages are left alone, so
/// signing out and in still works (the next page signs in again).
/// </summary>
public static class DevSignIn
{
    public static WebApplication UseDevSignIn(this WebApplication app, AuthOptions auth)
    {
        if (string.IsNullOrWhiteSpace(auth.DevSignInEmail))
        {
            return app;
        }

        if (!app.Environment.IsDevelopment())
        {
            app.Logger.LogWarning("Auth:DevSignInEmail is ignored outside the Development environment.");
            return app;
        }

        var email = auth.DevSignInEmail.Trim();
        app.Logger.LogWarning("Development sign-in is on: every request is signed in as {Email}.", email);
        app.Use(async (context, next) =>
        {
            if (context.User.Identity?.IsAuthenticated != true
                && !context.Request.Path.StartsWithSegments("/account", StringComparison.OrdinalIgnoreCase))
            {
                await SignInAsync(context, email);
            }

            await next();
        });
        return app;
    }

    private static async Task SignInAsync(HttpContext context, string email)
    {
        var users = context.RequestServices.GetRequiredService<UserManager<AppUser>>();
        if (await users.FindByEmailAsync(email) is not { } user)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DevSignIn))
                .LogWarning("Development sign-in: no account with the email {Email}.", email);
            return;
        }

        var signIn = context.RequestServices.GetRequiredService<SignInManager<AppUser>>();
        // The cookie is for the next requests; this one gets the user right away.
        await signIn.SignInAsync(user, isPersistent: true);
        context.User = await signIn.CreateUserPrincipalAsync(user);
    }
}
