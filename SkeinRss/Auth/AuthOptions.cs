namespace SkeinRss.Auth;

public class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Lets visitors create their own account on the sign-in page. Turn it off once your accounts exist.</summary>
    public bool AllowRegistration { get; set; } = true;

    public int MinPasswordLength { get; set; } = 8;
}
