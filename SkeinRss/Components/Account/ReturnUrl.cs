namespace SkeinRss.Components.Account;

public static class ReturnUrl
{
    /// <summary>Only paths on this site are allowed, so a sign-in link cannot send people elsewhere.</summary>
    public static bool IsLocal(string? url) =>
        !string.IsNullOrEmpty(url) && url[0] == '/' && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'));

    public static string OrHome(string? url) => IsLocal(url) ? url! : "/";
}