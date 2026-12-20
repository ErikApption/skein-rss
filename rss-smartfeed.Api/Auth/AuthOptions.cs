namespace RssSmartfeed.Api.Auth;

public class OidcClientOptions
{
    public string ClientId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public List<string> RedirectUris { get; set; } = [];
    public List<string> PostLogoutRedirectUris { get; set; } = [];
}

public class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>
    /// Public URL of this server as seen by clients, for example https://rss.example.com/.
    /// Needed behind a reverse proxy. Clients must use this exact value as their authority.
    /// </summary>
    public string? Issuer { get; set; }

    /// <summary>
    /// Allows the OIDC endpoints over plain HTTP. Only for a TLS-terminating reverse proxy or local development.
    /// </summary>
    public bool DisableTransportSecurity { get; set; }

    public bool AllowRegistration { get; set; } = true;
    public int MinPasswordLength { get; set; } = 8;
    public int AccessTokenMinutes { get; set; } = 60;
    public int RefreshTokenDays { get; set; } = 14;

    /// <summary>Folder for the persisted token signing certificate.</summary>
    public string KeysPath { get; set; } = "keys";

    /// <summary>Optional password protecting the signing certificate file.</summary>
    public string? KeyPassword { get; set; }

    /// <summary>Public (PKCE) clients allowed to sign in. Registered at startup.</summary>
    public List<OidcClientOptions> Clients { get; set; } = [];
}
