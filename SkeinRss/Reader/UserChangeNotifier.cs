namespace SkeinRss.Reader;

public enum UserChangeKind
{
    /// <summary>Read, read later or recently read changed.</summary>
    State,
    /// <summary>The user followed, unfollowed or recategorized a source.</summary>
    Sources,
}

/// <param name="UserId">The user whose devices should hear about it.</param>
/// <param name="Origin">The reader that made the change. It already knows, so it ignores its own change.</param>
public sealed record UserChange(string UserId, UserChangeKind Kind, Guid Origin);

/// <summary>
/// Tells every open circuit of a user that another circuit changed their data, so a phone and a laptop
/// stay in step. A singleton. Handlers run on the thread that made the change and must not block.
/// Works inside one server process. Several server instances would need a shared channel behind it.
/// </summary>
public interface IUserChangeNotifier
{
    event Action<UserChange>? Changed;

    void Publish(UserChange change);
}

public sealed class UserChangeNotifier(ILogger<UserChangeNotifier> logger) : IUserChangeNotifier
{
    public event Action<UserChange>? Changed;

    public void Publish(UserChange change) =>
        (Changed?.GetInvocationList().Cast<Action<UserChange>>() ?? [])
            .ToList()
            .ForEach(handler => Invoke(handler, change));

    /// <summary>One failing listener must not stop the others, nor the change itself.</summary>
    private void Invoke(Action<UserChange> handler, UserChange change)
    {
        try
        {
            handler(change);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "A user change listener failed.");
        }
    }
}