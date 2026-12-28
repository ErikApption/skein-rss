namespace SkeinRss.Auth;

public class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Lets visitors create their own account on the sign-in page. Turn it off once your accounts exist.</summary>
    public bool AllowRegistration { get; set; } = true;

    public int MinPasswordLength { get; set; } = 8;

    /// <summary>
    /// Takes the client address from the X-Forwarded-For header, so logs show the visitor and not the reverse proxy.
    /// Turn it on only when the app is reachable through the proxy alone: otherwise anyone can forge the header.
    /// </summary>
    public bool TrustForwardedHeaders { get; set; }

    /// <summary>
    /// Development only: every request is signed in as the existing account with this email, so no login is needed.
    /// Ignored (with a warning) in any other environment. Empty by default.
    /// </summary>
    public string? DevSignInEmail { get; set; }
}
