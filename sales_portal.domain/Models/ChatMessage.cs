using sales_portal.domain.Enums;

namespace sales_portal.domain.Models
{
    /// <summary>
    /// One message in a conversation. <see cref="Seq"/> is per conversation and assigned under the
    /// conversation row lock. Receipts are per message, set once and never cleared.
    /// </summary>
    public class ChatMessage : BaseEntity
    {
        public Guid ConversationId { get; set; }
        public long Seq { get; set; }
        public Guid SenderId { get; set; }
        public Guid ClientMessageId { get; set; }
        public ChatMessageKind Kind { get; set; }
        public string? Body { get; set; }
        public Guid? AttachmentId { get; set; }
        public DateTimeOffset? DeliveredAt { get; set; }
        public DateTimeOffset? ReadAt { get; set; }
    }
}
