namespace SkeinRss.Presentation;

internal static class UiThread
{
    /// <summary>
    /// MVUX runs commands and feeds on a background thread, but navigation touches XAML elements,
    /// which throws RPC_E_WRONG_THREAD (0x8001010E) off the UI thread. Run it through the dispatcher.
    /// </summary>
    public static ValueTask NavigateOnUi(this IDispatcher dispatcher, Func<Task> navigate, CancellationToken ct = default) =>
        dispatcher.ExecuteAsync(async _ => { await navigate(); }, ct);
}
