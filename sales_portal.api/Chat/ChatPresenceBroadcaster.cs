using sales_portal.core.Chat;

namespace sales_portal.api.Chat;

/// <summary>
/// Relays presence changes (including the delayed offline after the grace period) to every
/// connected client. Presence is visible to every authenticated user by design.
/// </summary>
public sealed class ChatPresenceBroadcaster : IHostedService
{
    private readonly IChatPresenceTracker _presence;
    private readonly IChatNotifier _notifier;
    private readonly ILogger<ChatPresenceBroadcaster> _logger;

    public ChatPresenceBroadcaster(
        IChatPresenceTracker presence, IChatNotifier notifier, ILogger<ChatPresenceBroadcaster> logger)
    {
        _presence = presence;
        _notifier = notifier;
        _logger = logger;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _presence.PresenceChanged += OnPresenceChanged;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        _presence.PresenceChanged -= OnPresenceChanged;
        return Task.CompletedTask;
    }

    private void OnPresenceChanged(Guid userId, bool online)
    {
        _ = BroadcastAsync(userId, online);
    }

    private async Task BroadcastAsync(Guid userId, bool online)
    {
        try
        {
            await _notifier.PresenceAsync(userId, online);
        }
        catch (Exception exception)
        {
            // Presence is best effort: a disconnected browser must not break the tracker.
            _logger.LogDebug(exception, "Presence broadcast failed for {UserId}.", userId);
        }
    }
}
