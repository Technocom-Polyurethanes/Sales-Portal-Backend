using sales_portal.domain.Enums;

namespace sales_portal.domain.Models
{
    /// <summary>
    /// A storage cleanup run. <see cref="Criteria"/> is the JSON of the filters, kept so a crashed
    /// or restarted job can resume by re-selecting the matching attachments.
    /// </summary>
    public class ChatPurgeJob : BaseEntity
    {
        public Guid RequestedBy { get; set; }
        public string Criteria { get; set; } = "{}";
        public ChatPurgeStatus Status { get; set; } = ChatPurgeStatus.Queued;
        public int FilesTotal { get; set; }
        public int FilesDone { get; set; }
        public long BytesFreed { get; set; }
        public string? Error { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
    }
}
