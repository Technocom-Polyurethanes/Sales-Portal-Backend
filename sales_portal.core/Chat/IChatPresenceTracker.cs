namespace sales_portal.core.Chat;

/// <summary>
/// Who is online right now. Online means "has at least one open connection", so several tabs
/// count once. Going offline has a grace period so a page refresh does not flicker.
/// </summary>
public interface IChatPresenceTracker
{
    bool IsOnline(Guid userId);

    IReadOnlyCollection<Guid> OnlineUserIds { get; }

    /// <summary>Open hub connections across all users (several tabs count several times).</summary>
    int ConnectionCount { get; }

    /// <summary>Registers a connection. Raises <see cref="PresenceChanged"/> on the first one.</summary>
    void Connected(Guid userId);

    /// <summary>
    /// Drops a connection. When it was the last one, the user is reported offline after the
    /// grace period unless a new connection arrives first.
    /// </summary>
    void Disconnected(Guid userId);

    /// <summary>Raised as (userId, online) when a user's effective presence changes.</summary>
    event Action<Guid, bool>? PresenceChanged;
}
