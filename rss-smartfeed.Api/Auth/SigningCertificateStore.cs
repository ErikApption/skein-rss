using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace RssSmartfeed.Api.Auth;

/// <summary>
/// Token signing and encryption need a stable key, otherwise every restart invalidates all tokens.
/// This creates a self-signed certificate on first start and reuses it afterwards.
/// </summary>
public static class SigningCertificateStore
{
    public static X509Certificate2 LoadOrCreate(string folder, string? password)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "oidc-signing.pfx");

        if (File.Exists(path))
        {
            return X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
        }

        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=rss-smartfeed-oidc", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, critical: true));

        using var created = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        var pfx = created.Export(X509ContentType.Pfx, password);

        // Write to a temp file first so a crash never leaves a half-written key behind.
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, pfx);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(temp, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        File.Move(temp, path, overwrite: true);
        return X509CertificateLoader.LoadPkcs12(pfx, password, X509KeyStorageFlags.EphemeralKeySet);
    }
}
