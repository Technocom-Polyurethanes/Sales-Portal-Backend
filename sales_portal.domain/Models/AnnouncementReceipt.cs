namespace sales_portal.domain.Models
{
    /// <summary>
    /// One row per active user per announcement, created at send time so "Seen by X of Y" is
    /// exact and offline users are counted.
    /// </summary>
    public class AnnouncementReceipt
    {
        public Guid AnnouncementId { get; set; }
        public Guid UserId { get; set; }
        public DateTimeOffset? DeliveredAt { get; set; }
        public DateTimeOffset? ReadAt { get; set; }
    }
}
