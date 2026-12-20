using System.Security.Claims;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using OpenIddict.Validation.AspNetCore;
using RssSmartfeed.Api.Data;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace RssSmartfeed.Api.Auth;

/// <summary>
/// The pass-through handlers behind OpenIddict's OIDC endpoints. OpenIddict validates the protocol
/// messages (PKCE, redirect URIs, client ids). These handlers only decide who the user is.
/// </summary>
public static class ConnectEndpoints
{
    public static void MapConnectEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapMethods("/connect/authorize", ["GET", "POST"], Authorize).AllowAnonymous();
        app.MapPost("/connect/token", Exchange).AllowAnonymous().DisableAntiforgery();
        app.MapMethods("/connect/logout", ["GET", "POST"], Logout).AllowAnonymous().DisableAntiforgery();
        app.MapMethods("/connect/userinfo", ["GET", "POST"], UserInfo)
            .RequireAuthorization(new AuthorizeAttribute
            {
                AuthenticationSchemes = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme,
            })
            .DisableAntiforgery();
    }

    private static async Task<IResult> Authorize(HttpContext http, UserManager<AppUser> users)
    {
        var request = http.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        var result = await http.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (!result.Succeeded || request.HasPromptValue(PromptValues.Login))
        {
            if (request.HasPromptValue(PromptValues.None))
            {
                return Results.Forbid(
                    new AuthenticationProperties(new Dictionary<string, string?>
                    {
                        [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.LoginRequired,
                        [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "The user is not logged in.",
                    }),
                    [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
            }

            // Send the user to the login page, then back here. The prompt is dropped to avoid a login loop.
            var query = http.Request.HasFormContentType
                ? http.Request.Form.Where(p => p.Key != Parameters.Prompt)
                : http.Request.Query.Where(p => p.Key != Parameters.Prompt);
            var returnUrl = http.Request.PathBase + http.Request.Path + QueryString.Create(query);
            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = returnUrl },
                [IdentityConstants.ApplicationScheme]);
        }

        var user = await users.GetUserAsync(result.Principal!);
        if (user is null)
        {
            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = http.Request.PathBase + http.Request.Path + http.Request.QueryString },
                [IdentityConstants.ApplicationScheme]);
        }

        var identity = new ClaimsIdentity(
            TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, await users.GetUserIdAsync(user))
            .SetClaim(Claims.Email, await users.GetEmailAsync(user))
            .SetClaim(Claims.Name, await users.GetUserNameAsync(user));
        identity.SetScopes(request.GetScopes());

        return SignIn(identity);
    }

    private static async Task<IResult> Exchange(HttpContext http, UserManager<AppUser> users)
    {
        var request = http.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
        {
            throw new InvalidOperationException("The specified grant type is not supported.");
        }

        var result = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        var principal = result.Principal!;

        // The account may have been deleted or locked since the code or refresh token was issued.
        var user = await users.FindByIdAsync(principal.GetClaim(Claims.Subject) ?? "");
        if (user is null || (users.SupportsUserLockout && await users.IsLockedOutAsync(user)))
        {
            return Results.Forbid(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = Errors.InvalidGrant,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = "The user is no longer allowed to sign in.",
                }),
                [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
        }

        return SignIn((ClaimsIdentity)principal.Identity!);
    }

    private static async Task<IResult> Logout(HttpContext http, SignInManager<AppUser> signIn)
    {
        await signIn.SignOutAsync();
        return Results.SignOut(
            new AuthenticationProperties { RedirectUri = "/" },
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    private static async Task<IResult> UserInfo(HttpContext http, UserManager<AppUser> users)
    {
        var user = await users.FindByIdAsync(http.User.GetClaim(Claims.Subject) ?? "");
        if (user is null)
        {
            return Results.Challenge(
                new AuthenticationProperties(new Dictionary<string, string?>
                {
                    [OpenIddictValidationAspNetCoreConstants.Properties.Error] = Errors.InvalidToken,
                    [OpenIddictValidationAspNetCoreConstants.Properties.ErrorDescription] = "The specified access token is bound to an account that no longer exists.",
                }),
                [OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme]);
        }

        var claims = new Dictionary<string, object> { [Claims.Subject] = await users.GetUserIdAsync(user) };
        if (http.User.HasScope(Scopes.Email))
        {
            claims[Claims.Email] = await users.GetEmailAsync(user) ?? "";
        }

        if (http.User.HasScope(Scopes.Profile))
        {
            claims[Claims.Name] = await users.GetUserNameAsync(user) ?? "";
        }

        return Results.Ok(claims);
    }

    private static IResult SignIn(ClaimsIdentity identity)
    {
        var principal = new ClaimsPrincipal(identity);
        if (principal.GetScopes().Length == 0)
        {
            principal.SetScopes(Scopes.OpenId);
        }

        principal.SetDestinations(GetDestinations);
        return Results.SignIn(principal, properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static IEnumerable<string> GetDestinations(Claim claim)
    {
        // Every claim goes into the access token. Identity tokens only get claims their scope allows.
        yield return Destinations.AccessToken;

        var principal = claim.Subject is null ? null : new ClaimsPrincipal(claim.Subject);
        var allowed = claim.Type switch
        {
            Claims.Subject => true,
            Claims.Name => principal?.HasScope(Scopes.Profile) == true,
            Claims.Email => principal?.HasScope(Scopes.Email) == true,
            _ => false,
        };

        if (allowed)
        {
            yield return Destinations.IdentityToken;
        }
    }
}
