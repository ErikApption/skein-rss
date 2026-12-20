namespace RssSmartfeed.Services.State;

/// <summary>
/// Small key/value store for per-device settings. The browser uses the app's local settings
/// (backed by localStorage). Other heads use files, so an unpackaged desktop app works too.
/// </summary>
public static class AppStorage
{
    public static string? Read(string key)
    {
        try
        {
            if (OperatingSystem.IsBrowser())
            {
                return Windows.Storage.ApplicationData.Current.LocalSettings.Values.TryGetValue(key, out var v) ? v as string : null;
            }

            var path = PathFor(key);
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    public static void Write(string key, string value)
    {
        try
        {
            if (OperatingSystem.IsBrowser())
            {
                Windows.Storage.ApplicationData.Current.LocalSettings.Values[key] = value;
                return;
            }

            var path = PathFor(key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // Settings are a convenience. The app keeps working without them.
        }
    }

    private static string PathFor(string key) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RssSmartfeed", key + ".txt");
}
