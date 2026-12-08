using sales_portal.domain.Enums;

namespace sales_portal.domain.Models
{
    /// <summary>
    /// One 1:1 thread. <see cref="DirectKey"/> is "{minUserId}:{maxUserId}", so the pair can only
    /// ever have one conversation even when both users message each other first at the same time.
    /// </summary>
    public class ChatConversation : BaseEntity
    {
        public ChatConversationType Type { get; set; } = ChatConversationType.Direct;
        public string DirectKey { get; set; } = default!;
        public long LastSeq { get; set; }
        public DateTimeOffset? LastMessageAt { get; set; }
    }
}
