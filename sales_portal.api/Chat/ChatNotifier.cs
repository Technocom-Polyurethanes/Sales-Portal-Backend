using Microsoft.AspNetCore.SignalR;
using sales_portal.core.Chat;
using sales_portal.core.DTOs;

namespace sales_portal.api.Chat;

/// <summary>Sends chat events through the hub. Users are addressed by their per-user group.</summary>
public sealed class ChatNotifier : IChatNotifier
{
    private readonly IHubContext<ChatHub> _hub;

    public ChatNotifier(IHubContext<ChatHub> hub) => _hub = hub;

    private Task ToUser(Guid userId, string method, object payload) =>
        _hub.Clients.Group(ChatHub.GroupFor(userId)).SendAsync(method, payload);

    public Task MessageCreatedAsync(
        IReadOnlyCollection<Guid> userIds, MessageDto message, ConversationSummaryDto conversation,
        CancellationToken cancellationToken = default) =>
        Task.WhenAll(userIds.Distinct().Select(userId =>
            _hub.Clients.Group(ChatHub.GroupFor(userId))
                .SendAsync("MessageCreated", message, conversation, cancellationToken)));

    public Task ReceiptAsync(
        Guid peerUserId, Guid conversationId, Guid userId, string kind, long upToSeq,
        DateTimeOffset at, CancellationToken cancellationToken = default) =>
        ToUser(peerUserId, "Receipt", new { conversationId, userId, kind, upToSeq, at });

    public Task PresenceAsync(
        Guid userId, bool online, CancellationToken cancellationToken = default) =>
        _hub.Clients.All.SendAsync("Presence", new { userId, online }, cancellationToken);

    public Task TypingAsync(
        Guid peerUserId, Guid conversationId, Guid userId, bool isTyping,
        CancellationToken cancellationToken = default) =>
        ToUser(peerUserId, "Typing", new { conversationId, userId, isTyping });

    public Task AnnouncementCreatedAsync(
        IReadOnlyCollection<Guid> userIds, AnnouncementDto announcement,
        CancellationToken cancellationToken = default) =>
        Task.WhenAll(userIds.Distinct().Select(userId =>
            _hub.Clients.Group(ChatHub.GroupFor(userId))
                .SendAsync("AnnouncementCreated", announcement, cancellationToken)));

    public Task AnnouncementReceiptAsync(
        Guid adminUserId, Guid announcementId, Guid userId, string kind, DateTimeOffset at,
        CancellationToken cancellationToken = default) =>
        ToUser(adminUserId, "AnnouncementReceipt", new { announcementId, userId, kind, at });
}
