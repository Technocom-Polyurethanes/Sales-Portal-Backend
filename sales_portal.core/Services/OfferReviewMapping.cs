using sales_portal.core.DTOs;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;

namespace sales_portal.core.Services;

internal static class OfferReviewMapping
{
    public static bool CanPrint(ReviewStatus reviewStatus, DateTimeOffset? releasedAt, UserRole? callerRole) =>
        callerRole == UserRole.Admin
        || reviewStatus is ReviewStatus.Approved or ReviewStatus.Exempt
        || releasedAt is not null;

    public static bool CanReview(
        bool isLatestVersion,
        Guid createdByUserId,
        Guid? submittedByUserId,
        Guid? callerId,
        UserRole? callerRole,
        bool issuedWithoutApproval = false)
    {
        if ((!isLatestVersion && !issuedWithoutApproval)
            || callerRole is not (UserRole.Admin or UserRole.Reviewer))
        {
            return false;
        }

        if (callerRole == UserRole.Admin)
        {
            return true;
        }

        return callerId.HasValue
            && callerId.Value != createdByUserId
            && callerId.Value != submittedByUserId;
    }

    public static bool IsIssuedWithoutApproval(
        OfferStatus status,
        ReviewStatus reviewStatus,
        DateTimeOffset? releasedAt) =>
        (status != OfferStatus.Draft && reviewStatus is not (ReviewStatus.Approved or ReviewStatus.Exempt))
        || releasedAt is not null;

    public static void ApplyToListItem(
        OfferListItemDto item,
        Guid createdByUserId,
        Guid? submittedByUserId,
        bool isLatestVersion,
        Guid? callerId,
        UserRole? callerRole)
    {
        item.IsReleased = item.ReleasedAt is not null;
        item.IssuedWithoutApproval = IsIssuedWithoutApproval(item.Status, item.ReviewStatus, item.ReleasedAt);
        item.CanPrint = CanPrint(item.ReviewStatus, item.ReleasedAt, callerRole);
        item.CanReview = CanReview(
            isLatestVersion,
            createdByUserId,
            submittedByUserId,
            callerId,
            callerRole,
            item.IssuedWithoutApproval);
    }

    public static void ApplyToDetail(
        OfferDetailDto detail,
        Offer offer,
        bool isLatestVersion,
        Guid? callerId,
        UserRole? callerRole)
    {
        detail.ReviewStatus = offer.ReviewStatus;
        detail.ContentRevision = offer.ContentRevision;
        detail.ReviewedByName = offer.ReviewedBy?.FullName ?? offer.ReviewedByName;
        detail.ReviewedAt = offer.ReviewedAt;
        detail.ReviewNotes = offer.ReviewNotes;
        detail.SubmittedByName = offer.SubmittedBy?.FullName ?? offer.SubmittedByName;
        detail.SubmittedForReviewAt = offer.SubmittedForReviewAt;
        detail.ReleasedAt = offer.ReleasedAt;
        detail.ReleasedByName = offer.ReleasedBy?.FullName;
        detail.ReleaseReason = offer.ReleaseReason;
        detail.IsReleased = offer.ReleasedAt is not null;
        detail.IssuedWithoutApproval = IsIssuedWithoutApproval(offer.Status, offer.ReviewStatus, offer.ReleasedAt);
        detail.CanPrint = CanPrint(offer.ReviewStatus, offer.ReleasedAt, callerRole);
        detail.CanReview = CanReview(
            isLatestVersion,
            offer.CreatedByUserId,
            offer.SubmittedByUserId,
            callerId,
            callerRole,
            detail.IssuedWithoutApproval);
    }
}
