namespace sales_portal.domain.Enums;

/// <summary>Review lifecycle state stored on offers and purchase orders.</summary>
public enum ReviewStatus
{
    NotSubmitted,
    PendingReview,
    Approved,
    ChangesRequested,
    Exempt
}
