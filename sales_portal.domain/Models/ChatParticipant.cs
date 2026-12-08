namespace sales_portal.domain.Models
{
    /// <summary>
    /// Membership of one user in one conversation. The watermarks are kept for unread counts,
    /// idempotency and cheap catch-up; they only ever move forward.
    /// </summary>
    public class ChatParticipant
    {
        public Guid ConversationId { get; set; }
        public Guid UserId { get; set; }
        public long LastDeliveredSeq { get; set; }
        public long LastReadSeq { get; set; }
        public DateTimeOffset JoinedAt { get; set; }
    }
}
