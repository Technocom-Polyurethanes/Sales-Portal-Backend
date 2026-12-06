using sales_portal.core.DTOs;

namespace sales_portal.core.Chat;

/// <summary>
/// Pushes chat events to connected clients (the SignalR hub in the API). The default instance
/// does nothing, so REST keeps working without a hub and tests stay simple.
/// </summary>
public interface IChatNotifier
{
    Task MessageCreatedAsync(
        IReadOnlyCollection<Guid> userIds, MessageDto message, ConversationSummaryDto conversation,
        CancellationToken cancellationToken = default);

    Task ReceiptAsync(
        Guid peerUserId, Guid conversationId, Guid userId, string kind, long upToSeq,
        DateTimeOffset at, CancellationToken cancellationToken = default);

    Task PresenceAsync(
        IReadOnlyCollection<Guid> userIds, Guid userId, bool online,
        CancellationToken cancellationToken = default);

    Task TypingAsync(
        Guid peerUserId, Guid conversationId, Guid userId, bool isTyping,
        CancellationToken cancellationToken = default);

    Task AnnouncementCreatedAsync(
        IReadOnlyCollection<Guid> userIds, AnnouncementDto announcement,
        CancellationToken cancellationToken = default);

    Task AnnouncementReceiptAsync(
        Guid adminUserId, Guid announcementId, Guid userId, string kind, DateTimeOffset at,
        CancellationToken cancellationToken = default);
}

public sealed class NoChatNotifier : IChatNotifier
{
    public static readonly NoChatNotifier Instance = new();

    public Task MessageCreatedAsync(
        IReadOnlyCollection<Guid> userIds, MessageDto message, ConversationSummaryDto conversation,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ReceiptAsync(
        Guid peerUserId, Guid conversationId, Guid userId, string kind, long upToSeq,
        DateTimeOffset at, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task PresenceAsync(
        IReadOnlyCollection<Guid> userIds, Guid userId, bool online,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task TypingAsync(
        Guid peerUserId, Guid conversationId, Guid userId, bool isTyping,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task AnnouncementCreatedAsync(
        IReadOnlyCollection<Guid> userIds, AnnouncementDto announcement,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task AnnouncementReceiptAsync(
        Guid adminUserId, Guid announcementId, Guid userId, string kind, DateTimeOffset at,
        CancellationToken cancellationToken = default) => Task.CompletedTask;
}
