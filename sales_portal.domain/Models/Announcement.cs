namespace sales_portal.domain.Models
{
    /// <summary>An admin broadcast to every active user. It is read-only for recipients.</summary>
    public class Announcement : BaseEntity
    {
        public Guid AuthorId { get; set; }
        public string Body { get; set; } = default!;
        public Guid? AttachmentId { get; set; }
    }
}
