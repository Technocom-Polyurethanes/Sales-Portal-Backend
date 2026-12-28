using sales_portal.domain.Enums;

namespace sales_portal.core.DTOs;

public class OfferListItemDto
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public OfferType OfferType { get; set; }
    public int SerialNumber { get; set; }
    /// <summary>Calendar year the serial belongs to; fixed at creation and unchanged between versions.</summary>
    public int SequenceYear { get; set; }
    public int Version { get; set; }
    public Guid CustomerId { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? CustomerNameAr { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public string Currency { get; set; } = "EGP";
    public OfferStatus Status { get; set; }
    public ReviewStatus ReviewStatus { get; set; } = ReviewStatus.NotSubmitted;
    public int ContentRevision { get; set; } = 1;
    public string? ReviewedByName { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewNotes { get; set; }
    public string? SubmittedByName { get; set; }
    public DateTimeOffset? SubmittedForReviewAt { get; set; }
    public DateTimeOffset? ReleasedAt { get; set; }
    public string? ReleasedByName { get; set; }
    public string? ReleaseReason { get; set; }
    public bool IsReleased { get; set; }
    public bool IssuedWithoutApproval { get; set; }
    public bool CanPrint { get; set; }
    public bool CanReview { get; set; }
    public decimal Total { get; set; }
    public string? CreatedByName { get; set; }
    /// <summary>When this version was created. Never changes once the version exists.</summary>
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>When the first version (v1) of this offer was created; the same for every version of the chain.</summary>
    public DateTimeOffset RootCreatedAt { get; set; }
    public int VersionsCount { get; set; }
    public string? LastModifiedByName { get; set; }
    public DateTimeOffset LastModifiedAt { get; set; }
    public Guid? ParentOfferId { get; set; }
    public Guid RootOfferId { get; set; }
}
