using sales_portal.domain.Enums;

namespace sales_portal.core.DTOs;

public class SubmitReviewRequestDto
{
    public int ContentRevision { get; set; }
}

public class WithdrawReviewRequestDto
{
    public int ContentRevision { get; set; }
}

public enum ReviewDecision
{
    Approve,
    RequestChanges,
    Revoke
}

public class ReviewDecisionRequestDto
{
    public ReviewDecision Decision { get; set; }
    public string? Note { get; set; }
    public int ContentRevision { get; set; }
    public bool Override { get; set; }
    public string? OverrideReason { get; set; }
}

public class DocumentReviewDto
{
    public Guid Id { get; set; }
    public string DocumentType { get; set; } = string.Empty;
    public Guid DocumentId { get; set; }
    public int Version { get; set; }
    public string Action { get; set; } = string.Empty;
    public Guid? ActorUserId { get; set; }
    public string ActorName { get; set; } = string.Empty;
    public string? Note { get; set; }
    public int ContentRevision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public class PrintOfferRequestDto
{
    public DocumentLanguage? Language { get; set; }
}

public class PrintOfferResponseDto
{
    public ReviewStatus ReviewStatus { get; set; }
    public bool Released { get; set; }
}

public class ReleaseOfferRequestDto
{
    public string? Reason { get; set; }
}

public class ReviewQueueQueryDto
{
    public string? Type { get; set; }
    public ReviewStatus? Status { get; set; }
    public string? Search { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 20;
}

public class ReviewQueueItemDto
{
    public string Type { get; set; } = "offer";
    public Guid Id { get; set; }
    public string Reference { get; set; } = string.Empty;
    public string PartyName { get; set; } = string.Empty;
    public decimal Total { get; set; }
    public string Currency { get; set; } = "EGP";
    public int Version { get; set; }
    public OfferStatus DocumentStatus { get; set; }
    public ReviewStatus ReviewStatus { get; set; }
    public bool Released { get; set; }
    public bool IssuedWithoutApproval { get; set; }
    public string? SubmittedByName { get; set; }
    public DateTimeOffset? SubmittedForReviewAt { get; set; }
    public string? ReviewedByName { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public int ContentRevision { get; set; }
}

public class ReviewSummaryDto
{
    public int Pending { get; set; }
    public int ChangesRequested { get; set; }
    public int ApprovedThisMonth { get; set; }
}
