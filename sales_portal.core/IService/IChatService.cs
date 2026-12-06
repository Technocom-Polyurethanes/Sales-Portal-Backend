using sales_portal.core.DTOs;

namespace sales_portal.core.IService;

/// <summary>The 1:1 chat: search, conversation list, history, sending and receipts.</summary>
public interface IChatService
{
    Task<List<ChatUserSearchResultDto>> SearchUsersAsync(
        Guid me, string? query, int limit, CancellationToken cancellationToken);

    Task<List<ConversationSummaryDto>> ListConversationsAsync(
        Guid me, DateTimeOffset? updatedSince, CancellationToken cancellationToken);

    Task<MessagesPageDto> GetMessagesAsync(
        Guid me, Guid conversationId, long? before, long? after, int limit,
        CancellationToken cancellationToken);

    Task<SendMessageResponseDto> SendMessageAsync(
        Guid me, SendMessageRequestDto request, CancellationToken cancellationToken);

    Task AckDeliveredAsync(
        Guid me, Guid conversationId, long seq, CancellationToken cancellationToken);

    Task AckReadAsync(
        Guid me, Guid conversationId, long seq, CancellationToken cancellationToken);

    /// <summary>Transient typing signal; ignored for non-participants and never stored.</summary>
    Task SetTypingAsync(
        Guid me, Guid conversationId, bool isTyping, CancellationToken cancellationToken);

    Task<PresenceDto> GetPresenceAsync(CancellationToken cancellationToken);
}
