using sales_portal.domain.Models;

namespace sales_portal.domain.Interfaces;

/// <summary>
/// The persistence operations of chat that need row locks or atomic SQL. The API service keeps
/// the business rules; this keeps the concurrency rules (sequence assignment, watermarks).
/// </summary>
public interface IChatStore
{
    /// <summary>
    /// Returns the 1:1 conversation of two users, creating it (and both participants) when it
    /// does not exist. Safe when both users message each other first at the same moment.
    /// </summary>
    Task<ChatConversation> GetOrCreateDirectConversationAsync(
        Guid userA, Guid userB, DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>
    /// Locks the conversation row, assigns the next <see cref="ChatMessage.Seq"/>, persists the
    /// message (attaching <paramref name="attachAttachmentId"/> when given) and advances the
    /// sender's watermarks, all in one transaction. Throws
    /// <see cref="sales_portal.core.Exceptions.DuplicateChatMessageException"/> when the
    /// (sender, client message id) pair already exists.
    /// </summary>
    Task<ChatConversation> AppendMessageAsync(
        ChatMessage message, Guid? attachAttachmentId, IReadOnlyCollection<Guid> offerIds,
        DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>Stamps the peer's messages up to <paramref name="upToSeq"/> as delivered.</summary>
    Task<int> MarkDeliveredAsync(
        Guid conversationId, Guid recipientUserId, long upToSeq, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    /// <summary>Stamps the peer's messages up to <paramref name="upToSeq"/> as read (and delivered).</summary>
    Task<int> MarkReadAsync(
        Guid conversationId, Guid recipientUserId, long upToSeq, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<ChatParticipant?> FindParticipantAsync(
        Guid conversationId, Guid userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ChatParticipant>> GetParticipantsAsync(
        IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Guid>> GetConversationIdsForUserAsync(
        Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Offer mentions of the given messages, keyed by message id.</summary>
    Task<Dictionary<Guid, List<ChatMentionedOffer>>> GetMentionsAsync(
        IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken = default);
}
