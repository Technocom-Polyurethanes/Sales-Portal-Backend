using Microsoft.EntityFrameworkCore;
using sales_portal.core.Audit;
using sales_portal.core.Caching;
using sales_portal.core.Calculations;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.IService;
using sales_portal.core.Live;
using sales_portal.core.Notifications;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;

namespace sales_portal.core.Services;

public class ReviewService : IReviewService
{
    private readonly IRepository<Offer> _offers;
    private readonly IRepository<DocumentReview> _reviews;
    private readonly IRepository<User> _users;
    private readonly IOfferService _offerService;
    private readonly IReferenceDataCache _cache;
    private readonly IChangeBroadcaster _changes;
    private readonly ICurrentActor? _actor;
    private readonly INotificationPublisher? _publisher;
    private readonly IAuditContext? _audit;

    public ReviewService(
        IRepository<Offer> offers,
        IRepository<DocumentReview> reviews,
        IRepository<User> users,
        IOfferService offerService,
        IReferenceDataCache? cache = null,
        IChangeBroadcaster? changes = null,
        ICurrentActor? actor = null,
        INotificationPublisher? publisher = null,
        IAuditContext? audit = null)
    {
        _offers = offers;
        _reviews = reviews;
        _users = users;
        _offerService = offerService;
        _cache = cache ?? NoReferenceDataCache.Instance;
        _changes = changes ?? NoChangeBroadcaster.Instance;
        _actor = actor;
        _publisher = publisher;
        _audit = audit;
    }

    public async Task<OfferDetailDto> SubmitOfferAsync(
        Guid offerId,
        int contentRevision,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var offer = await _offers.GetAll()
            .Include(o => o.CreatedBy)
            .FirstOrDefaultAsync(o => o.Id == offerId, cancellationToken)
            ?? throw new NotFoundException("Offer was not found.");

        var reference = DisplayReference(offer);
        _audit?.SetEntity("offer", offer.Id, reference);

        if (offer.Status != OfferStatus.Draft)
        {
            throw new ConflictException("Only draft offers can be submitted for review.", "review.invalid_status");
        }

        var maxVersion = await _offers.GetAll()
            .AsNoTracking()
            .Where(o => o.RootOfferId == offer.RootOfferId)
            .MaxAsync(o => o.Version, cancellationToken);
        if (offer.Version < maxVersion)
        {
            throw new ConflictException("Only the latest version can be submitted for review.", "review.not_latest");
        }

        if (offer.ReviewStatus is not (ReviewStatus.NotSubmitted or ReviewStatus.ChangesRequested))
        {
            throw new ConflictException("This offer cannot be submitted in its current review state.", "review.invalid_state");
        }

        if (offer.ContentRevision != contentRevision)
        {
            throw new ConflictException("The offer was modified. Refresh before submitting for review.", "review.stale");
        }

        await _offerService.ValidateForIssueAsync(offerId, cancellationToken);

        var actor = await LoadActorAsync(actorUserId, cancellationToken);
        var now = DateTimeOffset.UtcNow;

        offer.ReviewStatus = ReviewStatus.PendingReview;
        offer.SubmittedForReviewAt = now;
        offer.SubmittedByUserId = actorUserId;
        offer.SubmittedByName = actor.FullName;

        await _reviews.AddAsync(new DocumentReview
        {
            DocumentType = "offer",
            DocumentId = offer.Id,
            RootId = offer.RootOfferId,
            Version = offer.Version,
            Action = "submitted",
            ActorUserId = actorUserId,
            ActorName = actor.FullName,
            ContentRevision = offer.ContentRevision
        });

        await SaveWithConcurrencyAsync(cancellationToken);
        PublishOfferAndReviewChanges();

        _publisher.PublishInBackground(new NotificationEvent(
            NotificationTypes.OfferReviewSubmitted,
            actorUserId,
            actor.FullName,
            "offer",
            offer.Id,
            reference,
            new Dictionary<string, object?> { ["version"] = offer.Version }));

        return await _offerService.GetByIdAsync(offer.Id, cancellationToken, actorUserId)
            ?? throw new NotFoundException("Offer was not found after submission.");
    }

    public async Task<OfferDetailDto> WithdrawOfferAsync(
        Guid offerId,
        int contentRevision,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var offer = await _offers.GetAll()
            .Include(o => o.CreatedBy)
            .FirstOrDefaultAsync(o => o.Id == offerId, cancellationToken)
            ?? throw new NotFoundException("Offer was not found.");

        _audit?.SetEntity("offer", offer.Id, DisplayReference(offer));

        if (offer.ReviewStatus != ReviewStatus.PendingReview)
        {
            throw new ConflictException("Only offers awaiting review can be withdrawn.", "review.invalid_state");
        }

        if (offer.ContentRevision != contentRevision)
        {
            throw new ConflictException("The offer was modified. Refresh before withdrawing.", "review.stale");
        }

        var actor = await LoadActorAsync(actorUserId, cancellationToken);
        offer.ReviewStatus = ReviewStatus.NotSubmitted;

        await _reviews.AddAsync(new DocumentReview
        {
            DocumentType = "offer",
            DocumentId = offer.Id,
            RootId = offer.RootOfferId,
            Version = offer.Version,
            Action = "withdrawn",
            ActorUserId = actorUserId,
            ActorName = actor.FullName,
            ContentRevision = offer.ContentRevision
        });

        await SaveWithConcurrencyAsync(cancellationToken);
        PublishOfferAndReviewChanges();

        return await _offerService.GetByIdAsync(offer.Id, cancellationToken, actorUserId)
            ?? throw new NotFoundException("Offer was not found after withdrawal.");
    }

    public async Task<OfferDetailDto> ReviewOfferAsync(
        Guid offerId,
        ReviewDecisionRequestDto dto,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var offer = await _offers.GetAll()
            .Include(o => o.CreatedBy)
            .FirstOrDefaultAsync(o => o.Id == offerId, cancellationToken)
            ?? throw new NotFoundException("Offer was not found.");

        var reference = DisplayReference(offer);
        _audit?.SetEntity("offer", offer.Id, reference);

        var actor = await LoadActorAsync(actorUserId, cancellationToken);
        var isAdmin = actor.Role == UserRole.Admin;

        if (dto.Override && !isAdmin)
        {
            throw new ForbiddenException("Only administrators can override workflow locks.", "admin.override_required");
        }

        if (offer.ContentRevision != dto.ContentRevision)
        {
            throw new ConflictException("The offer changed after it was loaded. Refresh and review again.", "review.stale");
        }

        var isSelf = actorUserId == offer.CreatedByUserId || actorUserId == offer.SubmittedByUserId;
        if (isSelf && !isAdmin)
        {
            throw new ForbiddenException("You cannot review an offer you created or submitted.", "review.self_review");
        }

        var trimmedNote = string.IsNullOrWhiteSpace(dto.Note) ? null : dto.Note.Trim();
        if (trimmedNote is { Length: > 1000 })
        {
            throw new ValidationException("Review note must be 1000 characters or fewer.");
        }

        if (dto.Decision is ReviewDecision.RequestChanges or ReviewDecision.Revoke && trimmedNote is null)
        {
            throw new ValidationException("A review note is required.");
        }

        var maxVersion = await _offers.GetAll()
            .AsNoTracking()
            .Where(o => o.RootOfferId == offer.RootOfferId)
            .MaxAsync(o => o.Version, cancellationToken);
        var isLatest = offer.Version >= maxVersion;
        var issuedWithoutApproval = OfferReviewMapping.IsIssuedWithoutApproval(
            offer.Status, offer.ReviewStatus, offer.ReleasedAt);

        var now = DateTimeOffset.UtcNow;
        string reviewAction;
        string notificationType;

        switch (dto.Decision)
        {
            case ReviewDecision.Approve:
                if (isSelf)
                {
                    if (!dto.Override)
                    {
                        throw new ConflictException(
                            "Confirm self-approval override to approve your own document.",
                            "review.self_approval");
                    }

                    AdminOverrideRecorder.RecordAdditional(
                        _audit, _publisher, actorUserId, actor.FullName, "offer", offer.Id, reference,
                        "self_approval", dto.OverrideReason,
                        new Dictionary<string, string> { ["selfApproval"] = "true" });
                }

                if ((!isLatest && !issuedWithoutApproval)
                    || (offer.ReviewStatus != ReviewStatus.PendingReview && !issuedWithoutApproval))
                {
                    if (!dto.Override)
                    {
                        if (!isLatest && !issuedWithoutApproval)
                        {
                            throw new ConflictException("Only the latest version can be reviewed.", "review.not_latest");
                        }

                        throw new ConflictException("Only offers awaiting review can be approved.", "review.invalid_state");
                    }

                    AdminOverrideRecorder.RecordAdditional(
                        _audit, _publisher, actorUserId, actor.FullName, "offer", offer.Id, reference,
                        "approve_unsubmitted", dto.OverrideReason);
                }

                offer.ReviewStatus = ReviewStatus.Approved;
                offer.ReviewedByUserId = actorUserId;
                offer.ReviewedByName = actor.FullName;
                offer.ReviewedAt = now;
                offer.ReviewNotes = trimmedNote;
                offer.ReleasedAt = null;
                offer.ReleasedByUserId = null;
                offer.ReleaseReason = null;
                reviewAction = "approved";
                notificationType = NotificationTypes.OfferReviewApproved;
                _audit?.SetAction(AuditActions.OfferReviewApproved);
                break;

            case ReviewDecision.RequestChanges:
                if (!isLatest)
                {
                    throw new ConflictException("Only the latest version can be reviewed.", "review.not_latest");
                }

                if (offer.ReviewStatus != ReviewStatus.PendingReview)
                {
                    throw new ConflictException("Changes can only be requested while an offer is awaiting review.", "review.invalid_state");
                }

                offer.ReviewStatus = ReviewStatus.ChangesRequested;
                offer.ReviewedByUserId = actorUserId;
                offer.ReviewedByName = actor.FullName;
                offer.ReviewedAt = now;
                offer.ReviewNotes = trimmedNote;
                reviewAction = "changes_requested";
                notificationType = NotificationTypes.OfferReviewChangesRequested;
                _audit?.SetAction(AuditActions.OfferReviewChangesRequested);
                break;

            case ReviewDecision.Revoke:
                if (offer.ReviewStatus != ReviewStatus.Approved)
                {
                    throw new ConflictException("Only an approved offer can have its approval revoked.", "review.invalid_state");
                }

                if (offer.Status != OfferStatus.Draft)
                {
                    if (!dto.Override)
                    {
                        throw new ConflictException("Approval cannot be revoked after the offer is issued.", "review.already_issued");
                    }

                    AdminOverrideRecorder.RecordAdditional(
                        _audit, _publisher, actorUserId, actor.FullName, "offer", offer.Id, reference,
                        "revoke_after_issue", dto.OverrideReason);
                }

                offer.ReviewStatus = ReviewStatus.ChangesRequested;
                offer.ReviewedByUserId = actorUserId;
                offer.ReviewedByName = actor.FullName;
                offer.ReviewedAt = now;
                offer.ReviewNotes = trimmedNote;
                reviewAction = "revoked";
                notificationType = NotificationTypes.OfferReviewRevoked;
                _audit?.SetAction(AuditActions.OfferReviewRevoked);
                break;

            default:
                throw new ValidationException("Unsupported review decision.");
        }

        if (trimmedNote is not null)
        {
            _audit?.AddDetail("note", trimmedNote);
        }

        await _reviews.AddAsync(new DocumentReview
        {
            DocumentType = "offer",
            DocumentId = offer.Id,
            RootId = offer.RootOfferId,
            Version = offer.Version,
            Action = reviewAction,
            ActorUserId = actorUserId,
            ActorName = actor.FullName,
            Note = trimmedNote,
            ContentRevision = offer.ContentRevision
        });

        await SaveWithConcurrencyAsync(cancellationToken);
        PublishOfferAndReviewChanges();

        var recipients = await BuildReviewRecipientsAsync(offer, actorUserId, cancellationToken);
        if (recipients.Length > 0)
        {
            var meta = new Dictionary<string, object?> { ["version"] = offer.Version };
            if (trimmedNote is not null)
            {
                meta["note"] = trimmedNote;
            }

            _publisher.PublishInBackground(new NotificationEvent(
                notificationType,
                actorUserId,
                actor.FullName,
                "offer",
                offer.Id,
                reference,
                meta,
                recipients));
        }

        return await _offerService.GetByIdAsync(offer.Id, cancellationToken, actorUserId)
            ?? throw new NotFoundException("Offer was not found after review.");
    }

    public async Task<IReadOnlyList<DocumentReviewDto>> GetOfferReviewsAsync(
        Guid offerId,
        CancellationToken cancellationToken)
    {
        var rootId = await _offers.GetAll()
            .AsNoTracking()
            .Where(o => o.Id == offerId)
            .Select(o => (Guid?)o.RootOfferId)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new NotFoundException("Offer was not found.");

        return await _reviews.GetAll()
            .AsNoTracking()
            .Where(r => r.DocumentType == "offer" && r.RootId == rootId)
            .OrderByDescending(r => r.CreatedAt)
            .ThenByDescending(r => r.Id)
            .Select(r => new DocumentReviewDto
            {
                Id = r.Id,
                DocumentType = r.DocumentType,
                DocumentId = r.DocumentId,
                Version = r.Version,
                Action = r.Action,
                ActorUserId = r.ActorUserId,
                ActorName = r.ActorUser != null ? r.ActorUser.FullName : r.ActorName,
                Note = r.Note,
                ContentRevision = r.ContentRevision,
                CreatedAt = r.CreatedAt
            })
            .ToListAsync(cancellationToken);
    }

    public async Task<PrintOfferResponseDto> AuthorizeOfferPrintAsync(
        Guid offerId,
        PrintOfferRequestDto dto,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var offer = await _offers.GetAll()
            .Include(o => o.CreatedBy)
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == offerId, cancellationToken)
            ?? throw new NotFoundException("Offer was not found.");

        var reference = DisplayReference(offer);
        _audit?.SetEntity("offer", offer.Id, reference);
        _audit?.AddDetail("language", (dto.Language ?? offer.DocumentLanguage).ToString());

        var actor = await LoadActorAsync(actorUserId, cancellationToken);
        if (!OfferReviewMapping.CanPrint(offer.ReviewStatus, offer.ReleasedAt, actor.Role))
        {
            throw new ForbiddenException(
                "This offer must be reviewed and approved before printing.",
                "review.required");
        }

        if (actor.Role == UserRole.Admin
            && offer.ReviewStatus is not (ReviewStatus.Approved or ReviewStatus.Exempt)
            && offer.ReleasedAt is null)
        {
            AdminOverrideRecorder.RecordAdditional(
                _audit, _publisher, actorUserId, actor.FullName, "offer", offer.Id, reference,
                "print_unapproved", null);
        }

        return new PrintOfferResponseDto
        {
            ReviewStatus = offer.ReviewStatus,
            Released = offer.ReleasedAt is not null
        };
    }

    public async Task<OfferDetailDto> ReleaseOfferAsync(
        Guid offerId,
        string? reason,
        Guid adminUserId,
        CancellationToken cancellationToken)
    {
        var offer = await _offers.GetAll()
            .Include(o => o.CreatedBy)
            .FirstOrDefaultAsync(o => o.Id == offerId, cancellationToken)
            ?? throw new NotFoundException("Offer was not found.");

        var reference = DisplayReference(offer);
        _audit?.SetEntity("offer", offer.Id, reference);

        var actor = await LoadActorAsync(adminUserId, cancellationToken);
        if (actor.Role != UserRole.Admin)
        {
            throw new ForbiddenException("Only administrators can release an unapproved offer.", "admin.override_required");
        }

        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        if (trimmedReason is { Length: > 500 })
        {
            throw new ValidationException("Release reason must be 500 characters or fewer.");
        }

        offer.ReleasedAt = DateTimeOffset.UtcNow;
        offer.ReleasedByUserId = adminUserId;
        offer.ReleaseReason = trimmedReason;

        await SaveWithConcurrencyAsync(cancellationToken);
        PublishOfferAndReviewChanges();

        AdminOverrideRecorder.RecordPrimary(
            _audit, _publisher, adminUserId, actor.FullName, "offer", offer.Id, reference,
            "release_without_review", trimmedReason);

        return await _offerService.GetByIdAsync(offer.Id, cancellationToken, adminUserId)
            ?? throw new NotFoundException("Offer was not found after release.");
    }

    public async Task<OfferDetailDto> WithdrawOfferReleaseAsync(
        Guid offerId,
        Guid adminUserId,
        CancellationToken cancellationToken)
    {
        var offer = await _offers.GetAll()
            .Include(o => o.CreatedBy)
            .FirstOrDefaultAsync(o => o.Id == offerId, cancellationToken)
            ?? throw new NotFoundException("Offer was not found.");

        var reference = DisplayReference(offer);
        _audit?.SetEntity("offer", offer.Id, reference);

        var actor = await LoadActorAsync(adminUserId, cancellationToken);
        if (actor.Role != UserRole.Admin)
        {
            throw new ForbiddenException("Only administrators can withdraw a release.", "admin.override_required");
        }

        offer.ReleasedAt = null;
        offer.ReleasedByUserId = null;
        offer.ReleaseReason = null;

        await SaveWithConcurrencyAsync(cancellationToken);
        PublishOfferAndReviewChanges();

        AdminOverrideRecorder.RecordPrimary(
            _audit, _publisher, adminUserId, actor.FullName, "offer", offer.Id, reference,
            "withdraw_release", null);

        return await _offerService.GetByIdAsync(offer.Id, cancellationToken, adminUserId)
            ?? throw new NotFoundException("Offer was not found after release withdrawal.");
    }

    public async Task<PaginatedResultDto<ReviewQueueItemDto>> GetQueueAsync(
        ReviewQueueQueryDto query,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var actor = await LoadActorAsync(actorUserId, cancellationToken);
        if (actor.Role is not (UserRole.Admin or UserRole.Reviewer or UserRole.Sales))
        {
            throw new ForbiddenException("You do not have access to the review queue.");
        }

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);

        if (!string.IsNullOrWhiteSpace(query.Type)
            && !string.Equals(query.Type, "all", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(query.Type, "offer", StringComparison.OrdinalIgnoreCase))
        {
            return new PaginatedResultDto<ReviewQueueItemDto>
            {
                Items = [],
                Page = page,
                PageSize = pageSize,
                TotalCount = 0
            };
        }

        var offers = _offers.GetAll()
            .AsNoTracking()
            .Where(o =>
                !_offers.GetAll().Any(other =>
                    other.RootOfferId == o.RootOfferId && other.Version > o.Version)
                || (o.Status != OfferStatus.Draft && o.ReviewStatus != ReviewStatus.Approved && o.ReviewStatus != ReviewStatus.Exempt)
                || o.ReleasedAt != null);

        if (actor.Role == UserRole.Sales)
        {
            offers = offers.Where(o => o.CreatedByUserId == actorUserId || o.SubmittedByUserId == actorUserId);
        }

        if (query.Status.HasValue)
        {
            if (query.Status.Value == ReviewStatus.PendingReview)
            {
                offers = offers.Where(o =>
                    o.ReviewStatus == ReviewStatus.PendingReview
                    || (o.Status != OfferStatus.Draft && o.ReviewStatus != ReviewStatus.Approved && o.ReviewStatus != ReviewStatus.Exempt)
                    || o.ReleasedAt != null);
            }
            else
            {
                offers = offers.Where(o => o.ReviewStatus == query.Status.Value);
            }
        }
        else
        {
            offers = offers.Where(o =>
                o.ReviewStatus == ReviewStatus.PendingReview
                || o.ReviewStatus == ReviewStatus.ChangesRequested
                || (o.Status != OfferStatus.Draft && o.ReviewStatus != ReviewStatus.Approved && o.ReviewStatus != ReviewStatus.Exempt)
                || o.ReleasedAt != null);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLowerInvariant();
            offers = offers.Where(o =>
                o.Reference.ToLower().Contains(term)
                || o.Customer.Name.ToLower().Contains(term)
                || (o.Customer.NameAr != null && o.Customer.NameAr.ToLower().Contains(term)));
        }

        var totalCount = await offers.CountAsync(cancellationToken);
        var items = await offers
            .OrderBy(o => o.SubmittedForReviewAt ?? o.UpdatedAt)
            .ThenBy(o => o.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(o => new ReviewQueueItemDto
            {
                Type = "offer",
                Id = o.Id,
                Reference = o.Reference,
                PartyName = o.Customer.Name,
                Total = o.Total,
                Currency = o.Currency,
                Version = o.Version,
                DocumentStatus = o.Status,
                ReviewStatus = o.ReviewStatus,
                Released = o.ReleasedAt != null,
                IssuedWithoutApproval = (o.Status != OfferStatus.Draft
                    && o.ReviewStatus != ReviewStatus.Approved
                    && o.ReviewStatus != ReviewStatus.Exempt)
                    || o.ReleasedAt != null,
                SubmittedByName = o.SubmittedBy != null ? o.SubmittedBy.FullName : o.SubmittedByName,
                SubmittedForReviewAt = o.SubmittedForReviewAt,
                ReviewedByName = o.ReviewedBy != null ? o.ReviewedBy.FullName : o.ReviewedByName,
                ReviewedAt = o.ReviewedAt,
                ContentRevision = o.ContentRevision
            })
            .ToListAsync(cancellationToken);

        return new PaginatedResultDto<ReviewQueueItemDto>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount
        };
    }

    public async Task<ReviewSummaryDto> GetSummaryAsync(
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var actor = await LoadActorAsync(actorUserId, cancellationToken);
        if (actor.Role is not (UserRole.Admin or UserRole.Reviewer or UserRole.Sales))
        {
            throw new ForbiddenException("You do not have access to the review summary.");
        }

        var scoped = _offers.GetAll().AsNoTracking();
        if (actor.Role == UserRole.Sales)
        {
            scoped = scoped.Where(o => o.CreatedByUserId == actorUserId || o.SubmittedByUserId == actorUserId);
        }

        var latestOrUnapproved = scoped.Where(o =>
            !_offers.GetAll().Any(other =>
                other.RootOfferId == o.RootOfferId && other.Version > o.Version)
            || (o.Status != OfferStatus.Draft && o.ReviewStatus != ReviewStatus.Approved && o.ReviewStatus != ReviewStatus.Exempt)
            || o.ReleasedAt != null);

        var pending = await latestOrUnapproved.CountAsync(
            o => o.ReviewStatus == ReviewStatus.PendingReview
                || (o.Status != OfferStatus.Draft && o.ReviewStatus != ReviewStatus.Approved && o.ReviewStatus != ReviewStatus.Exempt)
                || o.ReleasedAt != null,
            cancellationToken);

        var changesRequested = await latestOrUnapproved.CountAsync(
            o => o.ReviewStatus == ReviewStatus.ChangesRequested,
            cancellationToken);

        var now = DateTimeOffset.UtcNow;
        var monthStart = new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var approvedThisMonth = await scoped.CountAsync(
            o => o.ReviewStatus == ReviewStatus.Approved
                && o.ReviewedAt != null
                && o.ReviewedAt >= monthStart,
            cancellationToken);

        return new ReviewSummaryDto
        {
            Pending = pending,
            ChangesRequested = changesRequested,
            ApprovedThisMonth = approvedThisMonth
        };
    }

    private async Task<Guid[]> BuildReviewRecipientsAsync(
        Offer offer,
        Guid actorUserId,
        CancellationToken cancellationToken)
    {
        var adminIds = await _users.GetAll()
            .AsNoTracking()
            .Where(u => u.IsActive && u.Role == UserRole.Admin)
            .Select(u => u.Id)
            .ToListAsync(cancellationToken);

        var targets = new HashSet<Guid>(adminIds) { offer.CreatedByUserId };
        if (offer.SubmittedByUserId is { } submitterId)
        {
            targets.Add(submitterId);
        }

        targets.Remove(actorUserId);
        return targets.ToArray();
    }

    private async Task<User> LoadActorAsync(Guid userId, CancellationToken cancellationToken)
    {
        return await _users.GetAll()
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new UnauthorizedException();
    }

    private async Task SaveWithConcurrencyAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _offers.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            throw new ConflictException("The offer was modified by another user. Refresh and try again.");
        }
    }

    private void PublishOfferAndReviewChanges()
    {
        _cache.Invalidate(CacheRegions.Offers);
        _changes.Publish([ChangeTopics.Reviews]);
    }

    private static string DisplayReference(Offer offer) =>
        ReferenceRules.IsValid(offer.Reference)
            ? offer.Reference
            : ReferenceRules.Build(
                offer.OfferType,
                ReferenceRules.TryGetSequence(offer.Reference, out var sequence) ? sequence : offer.SerialNumber,
                ReferenceRules.InitialsFrom(offer.CreatedBy?.Initials, offer.CreatedBy?.FullName),
                offer.SequenceYear > 0 ? offer.SequenceYear : offer.IssueDate.Year);
}
