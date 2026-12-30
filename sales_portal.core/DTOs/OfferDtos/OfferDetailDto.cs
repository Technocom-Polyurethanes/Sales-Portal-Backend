using sales_portal.domain.Enums;

namespace sales_portal.core.DTOs;

public class OfferDetailDto
{
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public OfferType OfferType { get; set; }
    public int SerialNumber { get; set; }
    /// <summary>Calendar year the serial belongs to; fixed at creation and unchanged between versions.</summary>
    public int SequenceYear { get; set; }
    public int Version { get; set; }
    public Guid? ParentOfferId { get; set; }
    public Guid RootOfferId { get; set; }
    public Guid CustomerId { get; set; }
    public CustomerLookupItemDto? Customer { get; set; }
    public Guid CreatedByUserId { get; set; }
    public string? CreatedByName { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public string? UpdatedByName { get; set; }
    public int VersionsCount { get; set; }
    public string? Attention { get; set; }
    public string? AttentionAr { get; set; }
    public string? TaxId { get; set; }
    public int ValidityDays { get; set; }
    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public Guid PaymentTermId { get; set; }
    public string? PaymentTermLabel { get; set; }
    public string Currency { get; set; } = "EGP";
    public DocumentLanguage DocumentLanguage { get; set; }
    public string? Notes { get; set; }
    public OfferDeliveryMode DeliveryMode { get; set; }
    public string? DeliveryText { get; set; }
    public string? DeliveryPlace { get; set; }
    public string? PaymentTermsText { get; set; }
    public string FormCode { get; set; } = string.Empty;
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

    /// <summary>Selected bank accounts; null for offers saved before per-offer selection existed.</summary>
    public Guid[]? BankAccountIds { get; set; }
    public decimal Subtotal { get; set; }
    public decimal OrderDiscount { get; set; }
    public decimal OrderDiscountPercent { get; set; }
    public decimal TaxPercent { get; set; }
    public decimal TaxAmount { get; set; }
    public bool OtherTaxEnabled { get; set; }
    public string OtherTaxName { get; set; } = string.Empty;
    public decimal OtherTaxPercent { get; set; }
    public decimal OtherTaxAmount { get; set; }
    public decimal Total { get; set; }
    /// <summary>When this version was created. Never changes once the version exists.</summary>
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>When the first version (v1) of this offer was created; the same for every version of the chain.</summary>
    public DateTimeOffset RootCreatedAt { get; set; }
    public List<OfferDraftLineDto> Lines { get; set; } = new();
    public List<OfferDraftDeliveryBatchDto> DeliveryBatches { get; set; } = new();
    public OfferDocumentDto? Document { get; set; }
}
