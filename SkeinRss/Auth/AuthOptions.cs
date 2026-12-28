namespace SkeinRss.Auth;

public class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Lets visitors create their own account on the sign-in page. Turn it off once your accounts exist.</summary>
    public bool AllowRegistration { get; set; } = true;

    public int MinPasswordLength { get; set; } = 8;

    /// <summary>
    /// Development only: every request is signed in as the existing account with this email, so no login is needed.
    /// Ignored (with a warning) in any other environment. Empty by default.
    /// </summary>
    public string? DevSignInEmail { get; set; }
}
