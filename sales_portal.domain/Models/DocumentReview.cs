namespace sales_portal.domain.Models;

/// <summary>Audit-style review timeline entry for an offer or purchase order chain.</summary>
public class DocumentReview : BaseEntity
{
    public string DocumentType { get; set; } = default!; // "offer" | "purchase_order"
    public Guid DocumentId { get; set; }
    public Guid RootId { get; set; }
    public int Version { get; set; }
    public string Action { get; set; } = default!; // submitted | withdrawn | approved | changes_requested | revoked | invalidated
    public Guid? ActorUserId { get; set; }
    public User? ActorUser { get; set; }
    public string ActorName { get; set; } = default!;
    public string? Note { get; set; }
    public int ContentRevision { get; set; }
}
