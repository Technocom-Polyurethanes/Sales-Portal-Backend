using System.Text.Json;
using System.Text.Json.Serialization;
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

public class OfferService : IOfferService
{
    private static readonly JsonSerializerOptions SnapshotJsonOptions = CreateSnapshotJsonOptions();

    private readonly IRepository<Offer> _offers;
    private readonly IRepository<OfferLine> _offerLines;
    private readonly IRepository<OfferLinePackaging> _offerLinePackagings;
    private readonly IRepository<OfferDeliveryBatch> _deliveryBatches;
    private readonly IRepository<OfferDeliveryAllocation> _deliveryAllocations;
    private readonly ICatalogService _catalogService;
    private readonly IOfferCalculator _calculator;
    private readonly IReferenceDataCache _cache;
    private readonly ICurrentActor? _actor;
    private readonly INotificationPublisher? _publisher;
    private readonly IDocumentSequenceStore? _sequences;
    private readonly IRepository<User>? _users;
    private readonly IAuditContext? _audit;
    private readonly IRepository<DocumentReview>? _reviews;
    private readonly IChangeBroadcaster _changes;

    public OfferService(
        IRepository<Offer> offers,
        IRepository<OfferLine> offerLines,
        IRepository<OfferLinePackaging> offerLinePackagings,
        IRepository<OfferDeliveryBatch> deliveryBatches,
        IRepository<OfferDeliveryAllocation> deliveryAllocations,
        ICatalogService catalogService,
        IOfferCalculator calculator,
        IReferenceDataCache? cache = null,
        ICurrentActor? actor = null,
        INotificationPublisher? publisher = null,
        IDocumentSequenceStore? sequences = null,
        IRepository<User>? users = null,
        IAuditContext? audit = null,
        IRepository<DocumentReview>? reviews = null,
        IChangeBroadcaster? changes = null)
    {
        _cache = cache ?? NoReferenceDataCache.Instance;
        _actor = actor;
        _publisher = publisher;
        _sequences = sequences;
        _users = users;
        _audit = audit;
        _reviews = reviews;
        _changes = changes ?? NoChangeBroadcaster.Instance;
        _offers = offers;
        _offerLines = offerLines;
        _offerLinePackagings = offerLinePackagings;
        _deliveryBatches = deliveryBatches;
        _deliveryAllocations = deliveryAllocations;
        _catalogService = catalogService;
        _calculator = calculator;
    }

    public async Task<OfferCalculateResponseDto> CalculateAsync(
        OfferDraftDto draft,
        Guid? currentUserId,
        CancellationToken cancellationToken)
    {
        draft.CreatedByUserId ??= currentUserId;

        var catalog = await LoadCatalogAsync(draft, cancellationToken, useDefaultBanks: true);
        return _calculator.Calculate(draft, catalog);
    }

    public async Task<PaginatedResultDto<OfferListItemDto>> GetListAsync(
        OfferQueryParamsDto query,
        CancellationToken cancellationToken,
        Guid? currentUserId = null)
    {
        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, 200);

        var offers = _offers.GetAll().AsNoTracking().AsQueryable();

        // LatestOnly is evaluated before search/status so the filters apply to the
        // highest-version row of each reference rather than to historical versions.
        if (query.LatestOnly)
        {
            offers = offers.Where(o =>
                !_offers.GetAll().Any(other =>
                    other.RootOfferId == o.RootOfferId && other.Version > o.Version));
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim().ToLowerInvariant();
            offers = offers.Where(o =>
                o.Reference.ToLower().Contains(term) ||
                o.Customer.Name.ToLower().Contains(term) ||
                (o.Customer.NameAr != null && o.Customer.NameAr.ToLower().Contains(term)));
        }

        if (query.Status.HasValue)
        {
            offers = offers.Where(o => o.Status == query.Status.Value);
        }

        if (query.ReviewStatus.HasValue)
        {
            offers = offers.Where(o => o.ReviewStatus == query.ReviewStatus.Value);
        }

        var sortBy = (query.SortBy ?? string.Empty).Trim().ToLowerInvariant();

        // Without an explicit direction the offer number / serial sorts ascending and every other
        // column keeps its previous default of newest/largest first.
        var isIdSort = sortBy is "" or "id" or "number";
        var isSerialSort = sortBy is "serialnumber" or "sequence";
        var ascending = string.IsNullOrWhiteSpace(query.SortDir)
            ? isIdSort || isSerialSort
            : string.Equals(query.SortDir, "asc", StringComparison.OrdinalIgnoreCase);

        IOrderedQueryable<Offer> ordered = (sortBy, ascending) switch
        {
            ("" or "id" or "number", true) => offers.OrderByDisplayedId(),
            ("" or "id" or "number", false) => offers.OrderByDisplayedIdDescending(),
            ("serialnumber" or "sequence", true) => offers.OrderBySerialNumber(),
            ("serialnumber" or "sequence", false) => offers.OrderBySerialNumberDescending(),
            ("createdat", true) => offers.OrderBy(o => o.CreatedAt),
            ("createdat", false) => offers.OrderByDescending(o => o.CreatedAt),
            ("reference", true) => offers.OrderBy(o => o.Reference),
            ("reference", false) => offers.OrderByDescending(o => o.Reference),
            ("total", true) => offers.OrderBy(o => o.Total),
            ("total", false) => offers.OrderByDescending(o => o.Total),
            ("issuedate", true) => offers.OrderBy(o => o.IssueDate),
            ("issuedate", false) => offers.OrderByDescending(o => o.IssueDate),
            (_, true) => offers.OrderBy(o => o.UpdatedAt),
            _ => offers.OrderByDescending(o => o.UpdatedAt)
        };

        var totalCount = await offers.CountAsync(cancellationToken);
        var rows = await ordered
            .ThenBy(o => o.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(o => new
            {
                o.CreatedByUserId,
                o.SubmittedByUserId,
                Item = new OfferListItemDto
                {
                    Id = o.Id,
                    Reference = o.Reference,
                    OfferType = o.OfferType,
                    SerialNumber = o.SerialNumber,
                    SequenceYear = o.SequenceYear > 0 ? o.SequenceYear : o.IssueDate.Year,
                    Version = o.Version,
                    CustomerId = o.CustomerId,
                    CustomerName = o.Customer.Name,
                    CustomerNameAr = o.Customer.NameAr,
                    IssueDate = o.IssueDate,
                    DueDate = o.DueDate,
                    Currency = o.Currency,
                    Status = o.Status,
                    ReviewStatus = o.ReviewStatus,
                    ContentRevision = o.ContentRevision,
                    ReviewedByName = o.ReviewedBy != null ? o.ReviewedBy.FullName : o.ReviewedByName,
                    ReviewedAt = o.ReviewedAt,
                    ReviewNotes = o.ReviewNotes,
                    SubmittedByName = o.SubmittedBy != null ? o.SubmittedBy.FullName : o.SubmittedByName,
                    SubmittedForReviewAt = o.SubmittedForReviewAt,
                    ReleasedAt = o.ReleasedAt,
                    ReleasedByName = o.ReleasedBy != null ? o.ReleasedBy.FullName : null,
                    ReleaseReason = o.ReleaseReason,
                    Total = o.Total,
                    CreatedByName = o.CreatedBy.FullName,
                    CreatedAt = o.CreatedAt,
                    UpdatedAt = o.UpdatedAt,
                    LastModifiedByName = o.UpdatedBy != null
                        ? o.UpdatedBy.FullName
                        : o.CreatedBy.FullName,
                    LastModifiedAt = o.UpdatedAt,
                    ParentOfferId = o.ParentOfferId,
                    RootOfferId = o.RootOfferId
                }
            })
            .ToListAsync(cancellationToken);

        var (callerId, callerRole) = await ResolveCallerAsync(currentUserId, cancellationToken);
        var items = rows.Select(r => r.Item).ToList();

        // One grouped query for the whole page instead of a correlated count per row.
        var rootIds = items.Select(item => item.RootOfferId).Distinct().ToList();
        if (rootIds.Count > 0)
        {
            var chains = await _offers.GetAll()
                .AsNoTracking()
                .Where(o => rootIds.Contains(o.RootOfferId))
                .GroupBy(o => o.RootOfferId)
                .Select(g => new
                {
                    RootOfferId = g.Key,
                    Count = g.Count(),
                    FirstCreatedAt = g.Min(o => o.CreatedAt),
                    MaxVersion = g.Max(o => o.Version)
                })
                .ToDictionaryAsync(x => x.RootOfferId, cancellationToken);

            foreach (var row in rows)
            {
                var item = row.Item;
                var isLatest = true;
                if (chains.TryGetValue(item.RootOfferId, out var chain))
                {
                    item.VersionsCount = chain.Count;
                    item.RootCreatedAt = chain.FirstCreatedAt;
                    isLatest = item.Version >= chain.MaxVersion;
                }
                else
                {
                    item.RootCreatedAt = item.CreatedAt;
                }

                OfferReviewMapping.ApplyToListItem(
                    item,
                    row.CreatedByUserId,
                    row.SubmittedByUserId,
                    isLatest,
                    callerId,
                    callerRole);
            }
        }

        return new PaginatedResultDto<OfferListItemDto>
        {
            Items = items,
            Page = page,
            PageSize = pageSize,
            TotalCount = totalCount
        };
    }

    public async Task<OfferDetailDto?> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken,
        Guid? currentUserId = null)
    {
        var offer = await FullOfferQuery()
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

        if (offer == null)
        {
            return null;
        }

        var (catalog, document) = await BuildLiveOfferViewAsync(offer, cancellationToken);
        var detail = MapOfferDetails(offer, catalog, document);
        var chain = await _offers.GetAll()
            .AsNoTracking()
            .Where(o => o.RootOfferId == offer.RootOfferId)
            .GroupBy(o => o.RootOfferId)
            .Select(g => new
            {
                Count = g.Count(),
                FirstCreatedAt = g.Min(o => o.CreatedAt),
                MaxVersion = g.Max(o => o.Version)
            })
            .FirstOrDefaultAsync(cancellationToken);

        detail.VersionsCount = chain?.Count ?? 1;
        // The offer is "created" when its first version was; a later version only has its own date.
        detail.RootCreatedAt = chain?.FirstCreatedAt ?? offer.CreatedAt;
        var (callerId, callerRole) = await ResolveCallerAsync(currentUserId, cancellationToken);
        var isLatest = offer.Version >= (chain?.MaxVersion ?? offer.Version);
        OfferReviewMapping.ApplyToDetail(detail, offer, isLatest, callerId, callerRole);
        return detail;
    }

    public async Task<OfferDocumentDto?> GetDocumentAsync(
        Guid id,
        CancellationToken cancellationToken,
        Guid? currentUserId = null)
    {
        var offer = await FullOfferQuery()
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

        if (offer == null)
        {
            return null;
        }

        var (callerId, callerRole) = await ResolveCallerAsync(currentUserId, cancellationToken);
        if (callerId.HasValue && !OfferReviewMapping.CanPrint(offer.ReviewStatus, offer.ReleasedAt, callerRole))
        {
            _audit?.SetEntity("offer", offer.Id, DisplayReference(offer));
            throw new ForbiddenException(
                "This offer must be reviewed and approved before printing.",
                "review.required");
        }

        return (await BuildLiveOfferViewAsync(offer, cancellationToken)).Document;
    }

    public async Task<List<OfferListItemDto>> GetVersionsAsync(
        Guid id,
        CancellationToken cancellationToken,
        Guid? currentUserId = null)
    {
        var rootOfferId = await _offers.GetAll()
            .AsNoTracking()
            .Where(o => o.Id == id)
            .Select(o => (Guid?)o.RootOfferId)
            .FirstOrDefaultAsync(cancellationToken);

        if (rootOfferId == null)
        {
            throw new NotFoundException("Offer was not found.");
        }

        var rows = await _offers.GetAll()
            .AsNoTracking()
            .Where(o => o.RootOfferId == rootOfferId)
            .OrderByDescending(o => o.Version)
            .ThenByDescending(o => o.CreatedAt)
            .Select(o => new
            {
                o.CreatedByUserId,
                o.SubmittedByUserId,
                Item = new OfferListItemDto
                {
                    Id = o.Id,
                    Reference = o.Reference,
                    OfferType = o.OfferType,
                    SerialNumber = o.SerialNumber,
                    SequenceYear = o.SequenceYear > 0 ? o.SequenceYear : o.IssueDate.Year,
                    Version = o.Version,
                    CustomerId = o.CustomerId,
                    CustomerName = o.Customer.Name,
                    CustomerNameAr = o.Customer.NameAr,
                    IssueDate = o.IssueDate,
                    DueDate = o.DueDate,
                    Currency = o.Currency,
                    Status = o.Status,
                    ReviewStatus = o.ReviewStatus,
                    ContentRevision = o.ContentRevision,
                    ReviewedByName = o.ReviewedBy != null ? o.ReviewedBy.FullName : o.ReviewedByName,
                    ReviewedAt = o.ReviewedAt,
                    ReviewNotes = o.ReviewNotes,
                    SubmittedByName = o.SubmittedBy != null ? o.SubmittedBy.FullName : o.SubmittedByName,
                    SubmittedForReviewAt = o.SubmittedForReviewAt,
                    ReleasedAt = o.ReleasedAt,
                    ReleasedByName = o.ReleasedBy != null ? o.ReleasedBy.FullName : null,
                    ReleaseReason = o.ReleaseReason,
                    Total = o.Total,
                    CreatedByName = o.CreatedBy.FullName,
                    CreatedAt = o.CreatedAt,
                    UpdatedAt = o.UpdatedAt,
                    LastModifiedByName = o.UpdatedBy != null
                        ? o.UpdatedBy.FullName
                        : o.CreatedBy.FullName,
                    LastModifiedAt = o.UpdatedAt,
                    ParentOfferId = o.ParentOfferId,
                    RootOfferId = o.RootOfferId
                }
            })
            .ToListAsync(cancellationToken);

        var (callerId, callerRole) = await ResolveCallerAsync(currentUserId, cancellationToken);
        var versions = rows.Select(r => r.Item).ToList();

        // Every row belongs to the same chain, so the count is the list length and the
        // offer's creation date is the earliest one in the list. Each row keeps its own CreatedAt.
        var rootCreatedAt = versions.Count > 0 ? versions.Min(version => version.CreatedAt) : default;
        var maxVersion = versions.Count > 0 ? versions.Max(version => version.Version) : 0;
        foreach (var row in rows)
        {
            var version = row.Item;
            version.VersionsCount = versions.Count;
            version.RootCreatedAt = rootCreatedAt;
            OfferReviewMapping.ApplyToListItem(
                version,
                row.CreatedByUserId,
                row.SubmittedByUserId,
                version.Version >= maxVersion,
                callerId,
                callerRole);
        }

        return versions;
    }

    public async Task<OfferNextSequenceDto> GetNextSequenceAsync(
        OfferType offerType,
        Guid? currentUserId,
        CancellationToken cancellationToken,
        DateOnly? issueDate = null)
    {
        var year = issueDate?.Year ?? DateTime.UtcNow.Year;
        var suggestedSequence = _sequences == null
            ? await LegacyMaxAsync(cancellationToken) + 1
            : await _sequences.PeekAsync(DocumentKind.Offer, year, cancellationToken);

        var catalog = await _catalogService.GetOfferCatalogAsync(null, currentUserId, cancellationToken);
        var initials = ReferenceRules.InitialsFrom(
            catalog.CreatedBy?.Initials,
            catalog.CreatedBy?.FullName);
        var isFirst = await IsFreshInstallAsync(cancellationToken);

        return new OfferNextSequenceDto
        {
            SuggestedSequence = suggestedSequence,
            SuggestedReference = ReferenceRules.Build(offerType, suggestedSequence, initials, year),
            IsFirstOffer = isFirst,
            IsFirstDocument = isFirst
        };
    }

    public async Task<OfferDetailDto> CreateAsync(
        OfferDraftDto draft,
        Guid currentUserId,
        CancellationToken cancellationToken,
        string? idempotencyKey = null)
    {
        if (draft.OfferType == null)
        {
            throw new ValidationException("Offer type is required.");
        }

        var key = ScopeIdempotencyKey(currentUserId, idempotencyKey);
        if (key is not null)
        {
            var existingId = await _offers.GetAll()
                .AsNoTracking()
                .Where(offer => offer.IdempotencyKey == key)
                .Select(offer => (Guid?)offer.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (existingId is { } id)
            {
                return await GetByIdAsync(id, cancellationToken, currentUserId)
                    ?? throw new NotFoundException("Offer was not found after creation.");
            }
        }

        await using var transaction = await _offers.BeginTransactionAsync(cancellationToken);
        try
        {
            draft.Version = draft.Version <= 0 ? 1 : draft.Version;
            var creatorUserId = currentUserId;
            draft.CreatedByUserId = creatorUserId;
            draft.Status = OfferStatus.Draft;
            draft.RootOfferId = null;

            var sequence = 0;
            var sequenceYear = draft.IssueDate.Year;
            string? initials = null;

            // A new version belongs to the chain of its parent and never consumes a number.
            if (draft.ParentOfferId is Guid parentOfferId)
            {
                var parent = await _offers.GetAll()
                    .AsNoTracking()
                    .Where(o => o.Id == parentOfferId)
                    .Select(o => new
                    {
                        o.RootOfferId,
                        o.Reference,
                        o.SerialNumber,
                        o.SequenceYear,
                        o.IssueDate,
                        o.CreatedByUserId
                    })
                    .FirstOrDefaultAsync(cancellationToken)
                    ?? throw new NotFoundException("The parent offer was not found.");

                if (ReferenceRules.TryParse(parent.Reference, out _, out var parentSequence, out var parentInitials, out var parentYear))
                {
                    sequence = parentSequence;
                    if (!string.IsNullOrWhiteSpace(parentInitials))
                        initials = parentInitials;
                    sequenceYear = parent.SequenceYear > 0
                        ? parent.SequenceYear
                        : (parentYear > 0 ? parentYear : parent.IssueDate.Year);
                }
                else
                {
                    sequence = parent.SerialNumber > 0
                        ? parent.SerialNumber
                        : (ReferenceRules.TryGetSequence(parent.Reference, out var legacySequence) ? legacySequence : 0);
                    sequenceYear = parent.SequenceYear > 0
                        ? parent.SequenceYear
                        : (ReferenceRules.TryParseDocument(parent.Reference, out _, out _, out _, out var docYear) && docYear > 0
                            ? docYear
                            : parent.IssueDate.Year);
                }

                draft.RootOfferId = parent.RootOfferId;
                creatorUserId = parent.CreatedByUserId;
                draft.CreatedByUserId = creatorUserId;
                draft.Version = await _offers.GetAll()
                    .Where(o => o.RootOfferId == parent.RootOfferId)
                    .MaxAsync(o => o.Version, cancellationToken) + 1;
            }
            else
            {
                var floor = await IsFreshInstallAsync(cancellationToken) && draft.SerialNumber > 1
                    ? draft.SerialNumber
                    : (int?)null;
                sequence = _sequences == null
                    ? (floor ?? await LegacyMaxAsync(cancellationToken) + 1)
                    : await _sequences.AllocateAsync(DocumentKind.Offer, sequenceYear, floor, cancellationToken);
            }

            var catalog = await LoadCatalogAsync(draft, cancellationToken, useDefaultBanks: true);
            if (string.IsNullOrWhiteSpace(initials))
            {
                initials = ReferenceRules.InitialsFrom(catalog.CreatedBy?.Initials, catalog.CreatedBy?.FullName);
            }

            draft.SerialNumber = sequence;
            draft.SequenceYear = sequenceYear;
            draft.Reference = ReferenceRules.Build(draft.OfferType.Value, sequence, initials, sequenceYear);

            var calculation = _calculator.Calculate(draft, catalog);
            ThrowIfInvalid(calculation);

            await EnsureReferenceIsFreeAsync(calculation.Draft, excludeOfferId: null, cancellationToken);

            var offer = new Offer
            {
                ReviewStatus = ReviewStatus.NotSubmitted,
                ContentRevision = 1
            };
            ApplyCalculatedOffer(offer, calculation, creatorUserId, currentUserId);
            offer.IdempotencyKey = key;
            await _offers.AddAsync(offer);
            await MarkNewChildrenAsAddedAsync(offer);

            await _offers.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            PublishCreatedAsync(offer);
            return await GetByIdAsync(offer.Id, cancellationToken, currentUserId)
                ?? throw new NotFoundException("Offer was not found after creation.");
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            if (key is not null)
            {
                _offers.ClearTracking();
                var existingId = await _offers.GetAll()
                    .AsNoTracking()
                    .Where(existing => existing.IdempotencyKey == key)
                    .Select(existing => (Guid?)existing.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (existingId is { } id)
                {
                    return await GetByIdAsync(id, cancellationToken, currentUserId)
                        ?? throw new NotFoundException("Offer was not found after creation.");
                }
            }
            throw new ConflictException("An offer with this reference and version already exists.");
        }
    }

    public async Task<OfferDetailDto> UpdateAsync(
        Guid id,
        OfferDraftDto draft,
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        var offer = await FullOfferQuery()
            .FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

        if (offer == null)
        {
            throw new NotFoundException("Offer was not found.");
        }

        await EnsureAdminOverrideAsync(draft.Override, currentUserId, cancellationToken);

        if (offer.Status != OfferStatus.Draft && !draft.Override)
        {
            throw new ConflictException("Only draft offers can be updated.", "status.locked");
        }

        if (draft.OfferType == null)
        {
            throw new ValidationException("Offer type is required.");
        }

        var actorName = await GetUserNameAsync(currentUserId, cancellationToken);
        if (offer.Status != OfferStatus.Draft && draft.Override)
        {
            AdminOverrideRecorder.RecordAdditional(
                _audit, _publisher, currentUserId, actorName, "offer", offer.Id, DisplayReference(offer),
                "edit_non_draft", draft.OverrideReason,
                new Dictionary<string, string> { ["status"] = offer.Status.ToString() });
        }

        // The reference is never taken from the client: the offer keeps its number,
        // initials and sequence year; only the type segment follows the selected offer type.
        var sequenceYear = offer.SequenceYear > 0 ? offer.SequenceYear : offer.IssueDate.Year;
        var sequence = offer.SerialNumber > 0
            ? offer.SerialNumber
            : (ReferenceRules.TryGetSequence(DisplayReference(offer), out var parsedSequence) ? parsedSequence : 0);

        // One transaction for the number change and the save: a failed save must not
        // consume the new number or free the old one while this offer still holds it.
        await using var transaction = await _offers.BeginTransactionAsync(cancellationToken);

        if (offer.Version == 1 && draft.IssueDate.Year != sequenceYear)
        {
            if (!await IsAdminAsync(currentUserId, cancellationToken))
            {
                throw new ValidationException(
                    $"The issue date must stay in {sequenceYear}; only an Admin may move a first-version offer to another year.");
            }

            // Admin override (2.3): move v1 to the new year, take a number there and free the old one.
            var oldYear = sequenceYear;
            var oldNumber = sequence;
            sequenceYear = draft.IssueDate.Year;
            sequence = _sequences == null
                ? await LegacyMaxAsync(cancellationToken) + 1
                : await _sequences.AllocateAsync(DocumentKind.Offer, sequenceYear, floor: null, cancellationToken);

            var isStandardYearlyReference = ReferenceRules.TryParseDocument(
                    offer.Reference, out var parsedType, out var parsedSeq, out _, out var parsedYear)
                && (parsedType is nameof(OfferType.Loc) or nameof(OfferType.Int))
                && parsedSeq == oldNumber
                && parsedYear == oldYear;

            _audit?.SetDescription($"Admin moved first-version offer from {oldYear} to {sequenceYear}");
            _audit?.AddDetail("previousReference", DisplayReference(offer));

            if (_sequences is IDocumentSequenceReleaser releaser
                && isStandardYearlyReference
                && oldNumber > 0
                && !await _offers.GetAll().AnyAsync(
                    o => o.Id != id && o.SequenceYear == oldYear && o.SerialNumber == oldNumber,
                    cancellationToken))
            {
                await releaser.ReleaseAsync(DocumentKind.Offer, oldYear, oldNumber, cancellationToken);
                _audit?.AddDetail("freedNumber", $"{DocumentKind.Offer}:{oldYear}:{oldNumber}");
            }

            AdminOverrideRecorder.RecordAdditional(
                _audit, _publisher, currentUserId, actorName, "offer", offer.Id, DisplayReference(offer),
                "cross_year_draft", draft.OverrideReason,
                new Dictionary<string, string>
                {
                    ["fromYear"] = oldYear.ToString(),
                    ["toYear"] = sequenceYear.ToString()
                });
        }

        draft.Reference = ReferenceRules.Build(draft.OfferType.Value, sequence,
            ReferenceRules.TryParse(DisplayReference(offer), out _, out _, out var initials)
                ? initials
                : ReferenceRules.InitialsFrom(offer.CreatedBy?.Initials, offer.CreatedBy?.FullName),
            sequenceYear);
        draft.SerialNumber = sequence;
        draft.SequenceYear = sequenceYear;

        draft.Version = draft.Version <= 0 ? offer.Version : draft.Version;
        draft.RootOfferId = offer.RootOfferId;
        draft.ParentOfferId = offer.ParentOfferId;
        draft.CreatedByUserId = offer.CreatedByUserId;
        draft.Status = offer.Status;

        var catalog = await LoadCatalogAsync(draft, cancellationToken);
        var calculation = _calculator.Calculate(draft, catalog);
        ThrowIfInvalid(calculation);

        await EnsureReferenceIsFreeAsync(calculation.Draft, excludeOfferId: id, cancellationToken);

        if (await _offers.GetAll().AnyAsync(
                o => o.Id != id &&
                     o.RootOfferId == offer.RootOfferId &&
                     o.Version == calculation.Draft.Version,
                cancellationToken))
        {
            throw new ConflictException("An offer with this reference and version already exists.");
        }

        var invalidated = false;
        try
        {
            RemoveOfferChildren(offer);
            await _offers.SaveChangesAsync(cancellationToken);

            // Start with a clean tracker so the replacement graph is inserted rather than
            // being mistaken for modifications to the entities that were just removed.
            _offers.ClearTracking();

            var trackedOffer = await _offers.GetAll().FirstAsync(o => o.Id == id, cancellationToken);
            ApplyCalculatedOffer(trackedOffer, calculation, trackedOffer.CreatedByUserId, currentUserId);

            trackedOffer.ContentRevision = offer.ContentRevision + 1;
            trackedOffer.ReleasedAt = null;
            trackedOffer.ReleasedByUserId = null;
            trackedOffer.ReleaseReason = null;

            if (offer.ReviewStatus is ReviewStatus.PendingReview or ReviewStatus.Approved or ReviewStatus.Exempt)
            {
                trackedOffer.ReviewStatus = ReviewStatus.NotSubmitted;
                trackedOffer.ReviewedByUserId = null;
                trackedOffer.ReviewedByName = null;
                trackedOffer.ReviewedAt = null;
                trackedOffer.ReviewNotes = null;
                invalidated = true;

                if (_reviews is not null)
                {
                    await _reviews.AddAsync(new DocumentReview
                    {
                        DocumentType = "offer",
                        DocumentId = trackedOffer.Id,
                        RootId = trackedOffer.RootOfferId,
                        Version = trackedOffer.Version,
                        Action = "invalidated",
                        ActorUserId = currentUserId,
                        ActorName = actorName,
                        ContentRevision = trackedOffer.ContentRevision
                    });
                }
            }

            // Lines and batches were replaced; when the header values are unchanged EF would not mark
            // the offer itself as modified and its modified date would stay stale. A different value
            // forces the update, SaveChanges then stamps the real time.
            trackedOffer.UpdatedAt = DateTimeOffset.UtcNow;
            await MarkNewChildrenAsAddedAsync(trackedOffer);

            await _offers.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            throw new ConflictException("The offer could not be updated.");
        }

        _cache.Invalidate(CacheRegions.Offers);
        if (invalidated)
        {
            _changes.Publish([ChangeTopics.Reviews]);
        }

        return await GetByIdAsync(id, cancellationToken, currentUserId)
            ?? throw new NotFoundException("Offer was not found after update.");
    }

    public async Task<OfferDetailDto> ReviseAsync(
        Guid id,
        Guid currentUserId,
        CancellationToken cancellationToken,
        string? idempotencyKey = null)
    {
        var key = ScopeIdempotencyKey(currentUserId, idempotencyKey);
        if (key is not null)
        {
            var existingId = await _offers.GetAll()
                .AsNoTracking()
                .Where(offer => offer.IdempotencyKey == key)
                .Select(offer => (Guid?)offer.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (existingId is { } existing)
            {
                return await GetByIdAsync(existing, cancellationToken, currentUserId)
                    ?? throw new NotFoundException("Offer was not found after revision.");
            }
        }

        var source = await FullOfferQuery()
            .AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == id, cancellationToken);

        if (source == null)
        {
            throw new NotFoundException("Offer was not found.");
        }

        var nextVersion = await _offers.GetAll()
            .Where(o => o.RootOfferId == source.RootOfferId)
            .MaxAsync(o => o.Version, cancellationToken) + 1;

        var draft = MapToDraft(source);
        draft.Id = null;
        draft.Version = nextVersion;
        draft.ParentOfferId = source.Id;
        draft.Status = OfferStatus.Draft;
        // A revision keeps the creator of the offer it comes from; only the editor changes.
        draft.CreatedByUserId = source.CreatedByUserId;
        await DropDeactivatedBanksAsync(draft, cancellationToken);

        var catalog = await LoadCatalogAsync(draft, cancellationToken);
        var calculation = _calculator.Calculate(draft, catalog);
        ThrowIfInvalid(calculation);

        calculation.Draft.Status = OfferStatus.Draft;

        // Every version has its own creation date: a revision is stamped with the time it is created
        // (by SaveChanges) and never inherits the date of an earlier version. The offer's first
        // creation date is exposed separately as RootCreatedAt.
        var revisedOffer = new Offer
        {
            ReviewStatus = ReviewStatus.NotSubmitted,
            ContentRevision = 1
        };
        ApplyCalculatedOffer(revisedOffer, calculation, source.CreatedByUserId, currentUserId);
        revisedOffer.IdempotencyKey = key;
        await _offers.AddAsync(revisedOffer);
        await MarkNewChildrenAsAddedAsync(revisedOffer);

        await using var transaction = await _offers.BeginTransactionAsync(cancellationToken);
        try
        {
            await _offers.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            await transaction.RollbackAsync(cancellationToken);
            if (key is not null)
            {
                _offers.ClearTracking();
                var existingId = await _offers.GetAll()
                    .AsNoTracking()
                    .Where(existing => existing.IdempotencyKey == key)
                    .Select(existing => (Guid?)existing.Id)
                    .FirstOrDefaultAsync(cancellationToken);
                if (existingId is { } existing)
                {
                    return await GetByIdAsync(existing, cancellationToken, currentUserId)
                        ?? throw new NotFoundException("Offer was not found after revision.");
                }
            }
            throw new ConflictException("A new revision could not be created.");
        }

        _cache.Invalidate(CacheRegions.Offers);
        _publisher.PublishInBackground(NotificationEventFactory.Create(
            _actor,
            NotificationTypes.OfferRevised,
            "offer",
            revisedOffer.Id,
            revisedOffer.Reference,
            new Dictionary<string, object?> { ["version"] = revisedOffer.Version }));

        return await GetByIdAsync(revisedOffer.Id, cancellationToken, currentUserId)
            ?? throw new NotFoundException("Offer was not found after revision.");
    }

    public async Task<OfferDetailDto> UpdateStatusAsync(
        Guid id,
        UpdateOfferStatusDto dto,
        Guid currentUserId,
        CancellationToken cancellationToken)
    {
        var offer = await _offers.GetByIdAsync(id);
        if (offer == null)
        {
            throw new NotFoundException("Offer was not found.");
        }

        await EnsureAdminOverrideAsync(dto.Override, currentUserId, cancellationToken);
        var actorName = await GetUserNameAsync(currentUserId, cancellationToken);
        var reference = DisplayReference(offer);

        if (!IsValidStatusTransition(offer.Status, dto.Status))
        {
            if (!dto.Override)
            {
                throw new ValidationException(
                    $"Cannot transition an offer from {offer.Status} to {dto.Status}.");
            }

            AdminOverrideRecorder.RecordAdditional(
                _audit, _publisher, currentUserId, actorName, "offer", offer.Id, reference,
                "status_order", dto.OverrideReason,
                new Dictionary<string, string>
                {
                    ["from"] = offer.Status.ToString(),
                    ["to"] = dto.Status.ToString()
                });
        }

        if (dto.Status == OfferStatus.Issued && offer.Status != OfferStatus.Issued)
        {
            try
            {
                await ValidateForIssueAsync(id, cancellationToken);
            }
            catch (OfferValidationException ex) when (dto.Override)
            {
                AdminOverrideRecorder.RecordAdditional(
                    _audit, _publisher, currentUserId, actorName, "offer", offer.Id, reference,
                    "issue_incomplete", dto.OverrideReason,
                    new Dictionary<string, string> { ["missingItems"] = string.Join("; ", ex.Errors) });
            }

            if (offer.ReviewStatus is not (ReviewStatus.Approved or ReviewStatus.Exempt))
            {
                if (!dto.Override)
                {
                    throw new ConflictException(
                        "Offer must be approved before it can be issued.",
                        code: "review.required");
                }

                AdminOverrideRecorder.RecordAdditional(
                    _audit, _publisher, currentUserId, actorName, "offer", offer.Id, reference,
                    "issue_without_approval", dto.OverrideReason);
            }
        }

        var previousStatus = offer.Status;
        offer.Status = dto.Status;
        offer.UpdatedByUserId = currentUserId;

        var document = ParseDocument(offer.SnapshotJson);
        if (document != null)
        {
            document.Metadata.Status = dto.Status;
            offer.SnapshotJson = JsonSerializer.Serialize(document, SnapshotJsonOptions);
        }

        _offers.Update(offer);

        try
        {
            await _offers.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            throw new ConflictException(
                "The offer was modified by another user. Refresh and try again.");
        }

        _cache.Invalidate(CacheRegions.Offers);
        if (previousStatus != dto.Status)
        {
            _publisher.PublishInBackground(NotificationEventFactory.Create(
                _actor,
                NotificationTypes.OfferStatusChanged,
                "offer",
                offer.Id,
                offer.Reference,
                new Dictionary<string, object?>
                {
                    ["from"] = previousStatus.ToString(),
                    ["to"] = dto.Status.ToString()
                }));
        }

        return await GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException("Offer was not found after status update.");
    }

    public async Task<bool> DeleteAsync(
        Guid id,
        CancellationToken cancellationToken)
    {
        var rootId = await _offers.GetAll()
            .Where(o => o.Id == id)
            .Select(o => (Guid?)o.RootOfferId)
            .FirstOrDefaultAsync(cancellationToken);
        if (rootId == null)
        {
            return false;
        }

        // One delete removes the whole chain, whichever version was selected in the UI.
        var versions = await _offers.GetAll()
            .Where(o => o.RootOfferId == rootId.Value)
            .ToListAsync(cancellationToken);
        var label = versions[0].Reference;
        _offers.RemoveRange(versions);

        var hasReviews = false;
        if (_reviews is not null)
        {
            var reviewRows = await _reviews.GetAll()
                .Where(r => r.DocumentType == "offer" && r.RootId == rootId.Value)
                .ToListAsync(cancellationToken);
            if (reviewRows.Count > 0)
            {
                _reviews.RemoveRange(reviewRows);
                hasReviews = true;
            }
        }

        await _offers.SaveChangesAsync(cancellationToken);
        _cache.Invalidate(CacheRegions.Offers);
        if (hasReviews)
        {
            _changes.Publish([ChangeTopics.Reviews]);
        }
        _publisher.PublishInBackground(NotificationEventFactory.Create(
            _actor,
            NotificationTypes.OfferDeleted,
            "offer",
            null,
            label));
        return true;
    }

    // Drafts may be saved incomplete, so "at least one line" is enforced only when issuing or submitting.
    public async Task ValidateForIssueAsync(Guid id, CancellationToken cancellationToken)
    {
        var source = await FullOfferQuery()
            .AsNoTracking()
            .FirstAsync(o => o.Id == id, cancellationToken);

        var draft = MapToDraft(source);
        var catalog = await LoadCatalogAsync(draft, cancellationToken);
        var calculation = _calculator.Calculate(draft, catalog);

        if (calculation.Lines.Count == 0)
        {
            calculation.ValidationErrors.Add("At least one line is required to issue an offer.");
        }

        if (calculation.Draft.DeliveryMode == OfferDeliveryMode.Text
            && string.IsNullOrWhiteSpace(calculation.Draft.DeliveryText))
        {
            calculation.ValidationErrors.Add("Delivery text is required to issue an offer with text delivery.");
        }

        ThrowIfInvalid(calculation);
    }

    // A reference and its (sequenceYear, serialNumber) each identify one offer chain.
    private async Task EnsureReferenceIsFreeAsync(
        OfferDraftDto draft,
        Guid? excludeOfferId,
        CancellationToken cancellationToken)
    {
        var rootOfferId = draft.RootOfferId;
        var serialNumber = draft.SerialNumber;
        var sequenceYear = draft.SequenceYear;
        var taken = await _offers.GetAll().AnyAsync(
            o => (rootOfferId == null || o.RootOfferId != rootOfferId) &&
                 (excludeOfferId == null || o.Id != excludeOfferId) &&
                 (o.Reference == draft.Reference ||
                  (serialNumber > 0 &&
                   sequenceYear > 0 &&
                   o.SerialNumber == serialNumber &&
                   (o.SequenceYear > 0 ? o.SequenceYear : o.IssueDate.Year) == sequenceYear)),
            cancellationToken);

        if (taken)
        {
            throw new ConflictException("An offer with this reference already exists.");
        }
    }

    private async Task<OfferCatalog> LoadCatalogAsync(
        OfferDraftDto draft,
        CancellationToken cancellationToken,
        bool useDefaultBanks = false)
    {
        var catalog = await _catalogService.GetOfferCatalogAsync(
            draft.CustomerId,
            draft.CreatedByUserId,
            cancellationToken);

        catalog.PaymentTerm = catalog.PaymentTerms.FirstOrDefault(pt => pt.Id == draft.PaymentTermId);

        // Bank accounts come from the active, sort-ordered catalog. A selection is resolved
        // once here so the calculation, snapshot and printed document all see the same list.
        // New drafts use the first two accounts; legacy offers keep their all-active selection.
        var availableBanks = catalog.BankAccounts;
        if (draft.BankAccountIds is null)
        {
            var defaults = useDefaultBanks
                ? availableBanks.Take(2).ToList()
                : availableBanks;
            catalog.BankAccounts = defaults;
            draft.BankAccountIds = defaults.Select(account => account.Id).ToArray();
        }
        else
        {
            var unknown = draft.BankAccountIds
                .FirstOrDefault(id => availableBanks.All(account => account.Id != id));
            if (unknown != Guid.Empty || draft.BankAccountIds.Contains(Guid.Empty))
            {
                var id = unknown != Guid.Empty ? unknown : Guid.Empty;
                throw new ValidationException($"Bank account {id} was not found or is inactive.");
            }

            var selected = draft.BankAccountIds.ToHashSet();
            catalog.BankAccounts = availableBanks
                .Where(account => selected.Contains(account.Id))
                .OrderBy(account => account.SortOrder)
                .ToList();
            draft.BankAccountIds = catalog.BankAccounts.Select(account => account.Id).ToArray();
        }

        return catalog;
    }

    // A new version is a draft, so it cannot take over an account that has since been deactivated.
    private async Task DropDeactivatedBanksAsync(OfferDraftDto draft, CancellationToken cancellationToken)
    {
        if (draft.BankAccountIds is not { Length: > 0 } selected)
        {
            return;
        }

        var catalog = await _catalogService.GetOfferCatalogAsync(
            draft.CustomerId,
            draft.CreatedByUserId,
            cancellationToken);
        var active = catalog.BankAccounts.Select(account => account.Id).ToHashSet();
        var kept = selected.Where(active.Contains).ToArray();

        // Null means "choose again", so a version never ends up with no bank by accident.
        draft.BankAccountIds = kept.Length > 0 ? kept : null;
    }

    private async Task<OfferCatalog> LoadCatalogForReadAsync(
        Offer offer,
        CancellationToken cancellationToken)
    {
        var catalog = await _catalogService.GetOfferCatalogAsync(
            offer.CustomerId,
            offer.CreatedByUserId,
            cancellationToken);

        catalog.Customer ??= offer.Customer;
        catalog.CreatedBy ??= offer.CreatedBy;
        catalog.PaymentTerm = catalog.PaymentTerms.FirstOrDefault(pt => pt.Id == offer.PaymentTermId)
            ?? offer.PaymentTerm;

        // Read paths never mutate offer.BankAccountIds and never reject deactivated/deleted banks.
        catalog.BankAccounts = BanksForRead(offer, catalog);

        return catalog;
    }

    // A draft shows only active accounts. Once an offer is issued, an account it was issued with
    // stays on it after that account is deactivated.
    private static List<BankAccount> BanksForRead(Offer offer, OfferCatalog catalog)
    {
        IEnumerable<BankAccount> banks = catalog.BankAccounts;
        var issued = offer.Status != OfferStatus.Draft;

        if (offer.BankAccountIds is null)
        {
            if (issued)
            {
                // Legacy offers have no selection: the stored snapshot says what was printed.
                var printed = (ParseDocument(offer.SnapshotJson)?.BankAccounts ?? [])
                    .Select(account => (account.AccountNumber, account.Iban))
                    .ToHashSet();
                banks = banks.Concat(catalog.InactiveBankAccounts
                    .Where(account => printed.Contains((account.AccountNumber, account.Iban))));
            }
        }
        else
        {
            if (issued)
            {
                banks = banks.Concat(catalog.InactiveBankAccounts);
            }

            var selected = offer.BankAccountIds.ToHashSet();
            banks = banks.Where(account => selected.Contains(account.Id));
        }

        return banks.OrderBy(account => account.SortOrder).ToList();
    }

    private async Task<(OfferCatalog Catalog, OfferDocumentDto Document)> BuildLiveOfferViewAsync(
        Offer offer,
        CancellationToken cancellationToken)
    {
        var catalog = await LoadCatalogForReadAsync(offer, cancellationToken);
        var draft = MapToDraft(offer);
        var calculation = _calculator.Calculate(draft, catalog);
        ApplyStoredAmounts(calculation.Document, offer);
        return (catalog, calculation.Document);
    }

    // Keep persisted line amounts, due date and totals so reading an offer reflects live master data
    // without silently repricing historical rows (e.g. legacy lines saved without a UOM).
    private static void ApplyStoredAmounts(OfferDocumentDto document, Offer offer)
    {
        var storedLinesById = offer.Lines.ToDictionary(line => line.Id);
        foreach (var item in document.Items)
        {
            if (storedLinesById.TryGetValue(item.OfferLineId, out var storedLine))
            {
                item.Amount = storedLine.Amount;
            }
        }

        document.Metadata.DueDate = offer.DueDate;
        document.Totals.Subtotal = offer.Subtotal;
        document.Totals.OrderDiscount = offer.OrderDiscount;
        document.Totals.OrderDiscountPercent = offer.OrderDiscountPercent;
        document.Totals.NetAfterDiscount = Math.Max(0m, MoneyMath.Round2(offer.Subtotal - offer.OrderDiscount));
        document.Totals.TaxPercent = offer.TaxPercent;
        document.Totals.TaxAmount = offer.TaxAmount;
        document.Totals.OtherTaxEnabled = offer.OtherTaxEnabled;
        document.Totals.OtherTaxName = offer.OtherTaxEnabled ? offer.OtherTaxName : string.Empty;
        document.Totals.OtherTaxPercent = offer.OtherTaxPercent;
        document.Totals.OtherTaxAmount = offer.OtherTaxAmount;
        document.Totals.Total = offer.Total;
    }

    private IQueryable<Offer> FullOfferQuery()
    {
        return _offers.GetAll()
            .Include(o => o.Customer)
            .Include(o => o.CreatedBy)
            .Include(o => o.UpdatedBy)
            .Include(o => o.SubmittedBy)
            .Include(o => o.ReviewedBy)
            .Include(o => o.ReleasedBy)
            .Include(o => o.PaymentTerm)
            .Include(o => o.Lines)
            .ThenInclude(l => l.Packaging)
            .Include(o => o.DeliveryBatches)
            .ThenInclude(b => b.Allocations)
            .AsSplitQuery();
    }

    private static OfferDetailDto MapOfferDetails(
        Offer offer,
        OfferCatalog catalog,
        OfferDocumentDto document)
    {
        var customer = catalog.Customer ?? offer.Customer;
        var materialsById = catalog.Materials.ToDictionary(m => m.Id);
        var packageTypesById = catalog.PackageTypes.ToDictionary(pt => pt.Id);

        return new OfferDetailDto
        {
            Id = offer.Id,
            Reference = DisplayReference(offer),
            OfferType = offer.OfferType,
            SerialNumber = offer.SerialNumber,
            SequenceYear = offer.SequenceYear > 0 ? offer.SequenceYear : offer.IssueDate.Year,
            Version = offer.Version,
            ParentOfferId = offer.ParentOfferId,
            RootOfferId = offer.RootOfferId,
            CustomerId = offer.CustomerId,
            Customer = customer == null
                ? null
                : new CustomerLookupItemDto
                {
                    Id = customer.Id,
                    CustomerCode = customer.CustomerCode,
                    Name = customer.Name,
                    NameAr = customer.NameAr,
                    ContactPerson = customer.ContactPerson,
                    ContactPersonAr = customer.ContactPersonAr,
                    City = customer.City,
                    CityAr = customer.CityAr,
                    Address = customer.Address,
                    AddressAr = customer.AddressAr,
                    TaxId = customer.TaxId,
                    DefaultCurrency = customer.DefaultCurrency,
                    Email = customer.Email,
                    Phone = customer.Phone
                },
            CreatedByUserId = offer.CreatedByUserId,
            CreatedByName = (catalog.CreatedBy ?? offer.CreatedBy)?.FullName,
            UpdatedByUserId = offer.UpdatedByUserId,
            UpdatedByName = offer.UpdatedBy?.FullName,
            Attention = offer.Attention,
            AttentionAr = offer.AttentionAr,
            TaxId = offer.TaxId,
            ValidityDays = offer.ValidityDays,
            IssueDate = offer.IssueDate,
            DueDate = offer.DueDate,
            PaymentTermId = offer.PaymentTermId,
            PaymentTermLabel = catalog.PaymentTerm?.Label ?? offer.PaymentTerm?.Label,
            Currency = offer.Currency,
            DocumentLanguage = offer.DocumentLanguage,
            Notes = offer.Notes,
            DeliveryMode = offer.DeliveryMode,
            DeliveryText = offer.DeliveryText,
            DeliveryPlace = offer.DeliveryPlace,
            PaymentTermsText = offer.PaymentTermsText,
            FormCode = offer.FormCode,
            Status = offer.Status,
            BankAccountIds = offer.BankAccountIds,
            Subtotal = offer.Subtotal,
            OrderDiscount = offer.OrderDiscount,
            OrderDiscountPercent = offer.OrderDiscountPercent,
            TaxPercent = offer.TaxPercent,
            TaxAmount = offer.TaxAmount,
            OtherTaxEnabled = offer.OtherTaxEnabled,
            OtherTaxName = offer.OtherTaxName,
            OtherTaxPercent = offer.OtherTaxPercent,
            OtherTaxAmount = offer.OtherTaxAmount,
            Total = offer.Total,
            CreatedAt = offer.CreatedAt,
            UpdatedAt = offer.UpdatedAt,
            Lines = offer.Lines
                .OrderBy(line => line.SortOrder)
                .Select(line => MapLine(line, materialsById, packageTypesById))
                .ToList(),
            DeliveryBatches = offer.DeliveryBatches
                .OrderBy(batch => batch.BatchNumber)
                .Select(MapBatch)
                .ToList(),
            Document = document
        };
    }

    // Stored legacy references are shown in the new format without rewriting old rows.
    private static string DisplayReference(Offer offer)
        => ReferenceRules.IsValid(offer.Reference)
            ? offer.Reference
            : ReferenceRules.Build(
                offer.OfferType,
                ReferenceRules.TryGetSequence(offer.Reference, out var sequence)
                    ? sequence
                    : offer.SerialNumber,
                ReferenceRules.InitialsFrom(offer.CreatedBy?.Initials, offer.CreatedBy?.FullName),
                offer.SequenceYear > 0 ? offer.SequenceYear : offer.IssueDate.Year);

    private static OfferDraftDto MapToDraft(Offer offer)
    {
        return new OfferDraftDto
        {
            Id = offer.Id,
            Reference = DisplayReference(offer),
            OfferType = offer.OfferType,
            SerialNumber = offer.SerialNumber,
            SequenceYear = offer.SequenceYear > 0 ? offer.SequenceYear : offer.IssueDate.Year,
            Version = offer.Version,
            ParentOfferId = offer.ParentOfferId,
            RootOfferId = offer.RootOfferId,
            CustomerId = offer.CustomerId,
            CreatedByUserId = offer.CreatedByUserId,
            Attention = offer.Attention,
            AttentionAr = offer.AttentionAr,
            TaxId = offer.TaxId,
            ValidityDays = offer.ValidityDays,
            IssueDate = offer.IssueDate,
            DueDate = offer.DueDate,
            PaymentTermId = offer.PaymentTermId,
            Currency = offer.Currency,
            DocumentLanguage = offer.DocumentLanguage,
            Notes = offer.Notes,
            DeliveryMode = offer.DeliveryMode,
            DeliveryText = offer.DeliveryText,
            DeliveryPlace = offer.DeliveryPlace,
            PaymentTermsText = offer.PaymentTermsText,
            FormCode = offer.FormCode,
            Status = offer.Status,
            BankAccountIds = offer.BankAccountIds,
            OrderDiscount = offer.OrderDiscount,
            // Pass the stored percent when it reproduces the exact discount; otherwise pass 0 so
            // flat-amount discounts (e.g. 1000 of 3000 = 33.33%) don't drift during recalculation.
            OrderDiscountPercent = offer.OrderDiscount > 0m &&
                MoneyMath.Round2(offer.Subtotal * (offer.OrderDiscountPercent / 100m)) != offer.OrderDiscount
                ? 0m
                : offer.OrderDiscountPercent,
            TaxPercent = offer.TaxPercent,
            OtherTaxEnabled = offer.OtherTaxEnabled,
            OtherTaxName = offer.OtherTaxName,
            OtherTaxPercent = offer.OtherTaxPercent,
            Lines = offer.Lines
                .OrderBy(line => line.SortOrder)
                .Select(line => MapLine(line))
                .ToList(),
            DeliveryBatches = offer.DeliveryBatches
                .OrderBy(batch => batch.BatchNumber)
                .Select(MapBatch)
                .ToList()
        };
    }

    private static OfferDraftLineDto MapLine(
        OfferLine line,
        IReadOnlyDictionary<Guid, Material>? materialsById = null,
        IReadOnlyDictionary<Guid, PackageType>? packageTypesById = null)
    {
        var uom = OfferUnitOfMeasure.Normalize(line.Uom);
        Material? material = null;
        materialsById?.TryGetValue(line.MaterialId, out material);

        return new OfferDraftLineDto
        {
            Id = line.Id,
            SortOrder = line.SortOrder,
            MaterialId = line.MaterialId,
            MaterialCode = material?.ItemCode,
            MaterialName = material?.Name,
            Category = material?.Category,
            RatePerKg = line.RatePerKg,
            Uom = uom,
            Quantity = OfferUnitOfMeasure.BilledQuantity(
                line.QuantityKg,
                line.Packaging.Sum(packaging => packaging.Packages),
                uom),
            QuantityKg = line.QuantityKg,
            Amount = line.Amount,
            DiscountPercent = line.DiscountPercent,
            ShowSpecifications = line.ShowSpecifications,
            CustomSpecifications = line.CustomSpecifications,
            Packaging = line.Packaging
                .OrderBy(packaging => packaging.SortOrder)
                .Select(packaging =>
                {
                    PackageType? packageType = null;
                    packageTypesById?.TryGetValue(packaging.PackageTypeId, out packageType);
                    return new OfferDraftPackagingDto
                    {
                        Id = packaging.Id,
                        SortOrder = packaging.SortOrder,
                        PackageTypeId = packaging.PackageTypeId,
                        PackageTypeName = packageType?.Name,
                        PackageTypeNameAr = packageType?.NameAr,
                        WeightPerPackageKg = packaging.WeightPerPackageKg,
                        Packages = packaging.Packages
                    };
                })
                .ToList()
        };
    }

    private static OfferDraftDeliveryBatchDto MapBatch(OfferDeliveryBatch batch)
    {
        return new OfferDraftDeliveryBatchDto
        {
            Id = batch.Id,
            BatchNumber = batch.BatchNumber,
            DeliveryDate = batch.DeliveryDate,
            Allocations = batch.Allocations
                .OrderBy(allocation => allocation.Id)
                .Select(allocation => new OfferDraftDeliveryAllocationDto
                {
                    Id = allocation.Id,
                    OfferLineId = allocation.OfferLineId,
                    OfferLinePackagingId = allocation.OfferLinePackagingId,
                    MaterialId = allocation.MaterialId,
                    PackageTypeId = allocation.PackageTypeId,
                    Packages = allocation.Packages
                })
                .ToList()
        };
    }

    private static void ApplyCalculatedOffer(
        Offer offer,
        OfferCalculateResponseDto calculation,
        Guid createdByUserId,
        Guid? updatedByUserId = null)
    {
        var draft = calculation.Draft;

        offer.Reference = draft.Reference.Trim();
        offer.OfferType = draft.OfferType ?? OfferType.Loc;
        offer.SerialNumber = draft.SerialNumber;
        offer.Version = draft.Version <= 0 ? 1 : draft.Version;
        offer.SequenceYear = draft.SequenceYear > 0 ? draft.SequenceYear : draft.IssueDate.Year;
        offer.ParentOfferId = draft.ParentOfferId;
        offer.RootOfferId = draft.RootOfferId ?? offer.Id;
        offer.CustomerId = draft.CustomerId;
        offer.CreatedByUserId = createdByUserId;
        offer.UpdatedByUserId = updatedByUserId ?? createdByUserId;
        offer.Attention = draft.Attention;
        offer.AttentionAr = draft.AttentionAr;
        offer.TaxId = draft.TaxId;
        offer.ValidityDays = draft.ValidityDays;
        offer.IssueDate = draft.IssueDate;
        offer.DueDate = calculation.Totals.DueDate;
        offer.PaymentTermId = draft.PaymentTermId;
        offer.Currency = draft.Currency;
        offer.DocumentLanguage = draft.DocumentLanguage;
        offer.Notes = draft.Notes;
        offer.DeliveryMode = draft.DeliveryMode;
        offer.DeliveryText = draft.DeliveryText;
        offer.DeliveryPlace = draft.DeliveryPlace;
        offer.PaymentTermsText = draft.PaymentTermsText;
        offer.FormCode = calculation.Document.FormCode;
        offer.Status = draft.Status;
        offer.BankAccountIds = draft.BankAccountIds;
        offer.Subtotal = calculation.Totals.Subtotal;
        offer.OrderDiscount = calculation.Totals.OrderDiscount;
        offer.OrderDiscountPercent = calculation.Totals.OrderDiscountPercent;
        offer.TaxPercent = calculation.Totals.TaxPercent;
        offer.TaxAmount = calculation.Totals.TaxAmount;
        offer.OtherTaxEnabled = calculation.Totals.OtherTaxEnabled;
        offer.OtherTaxName = calculation.Totals.OtherTaxName;
        offer.OtherTaxPercent = calculation.Totals.OtherTaxPercent;
        offer.OtherTaxAmount = calculation.Totals.OtherTaxAmount;
        offer.Total = calculation.Totals.Total;
        offer.SnapshotJson = JsonSerializer.Serialize(calculation.Document, SnapshotJsonOptions);

        var lineIdMap = new Dictionary<Guid, Guid>();
        var packagingIdMap = new Dictionary<Guid, Guid>();

        foreach (var calculatedLine in calculation.Lines.OrderBy(line => line.SortOrder))
        {
            var line = new OfferLine
            {
                Id = Guid.NewGuid(),
                SortOrder = calculatedLine.SortOrder,
                MaterialId = calculatedLine.MaterialId,
                MaterialCode = calculatedLine.MaterialCode,
                MaterialName = calculatedLine.MaterialName,
                Category = calculatedLine.Category,
                RatePerKg = calculatedLine.RatePerKg,
                // QuantityKg stays the weight; billed Quantity is derived from it, packaging and Uom on read.
                Uom = OfferUnitOfMeasure.Normalize(calculatedLine.Uom),
                DiscountPercent = 0m,
                QuantityKg = calculatedLine.QuantityKg,
                Amount = calculatedLine.Amount,
                ShowSpecifications = calculatedLine.ShowSpecifications,
                CustomSpecifications = calculatedLine.CustomSpecifications
            };

            lineIdMap[calculatedLine.Id] = line.Id;

            foreach (var calculatedPackaging in calculatedLine.Packaging.OrderBy(packaging => packaging.SortOrder))
            {
                var packaging = new OfferLinePackaging
                {
                    Id = Guid.NewGuid(),
                    SortOrder = calculatedPackaging.SortOrder,
                    PackageTypeId = calculatedPackaging.PackageTypeId,
                    PackageTypeName = calculatedPackaging.PackageTypeName,
                    PackageTypeNameAr = calculatedPackaging.PackageTypeNameAr,
                    WeightPerPackageKg = calculatedPackaging.WeightPerPackageKg,
                    Packages = calculatedPackaging.Packages
                };

                packagingIdMap[calculatedPackaging.Id] = packaging.Id;
                line.Packaging.Add(packaging);
            }

            offer.Lines.Add(line);
        }

        foreach (var calculatedBatch in calculation.DeliveryBatches.OrderBy(batch => batch.BatchNumber))
        {
            var batch = new OfferDeliveryBatch
            {
                Id = Guid.NewGuid(),
                BatchNumber = calculatedBatch.BatchNumber,
                DeliveryDate = calculatedBatch.DeliveryDate
            };

            foreach (var calculatedAllocation in calculatedBatch.Allocations)
            {
                if (!lineIdMap.TryGetValue(calculatedAllocation.OfferLineId, out var lineId) ||
                    !packagingIdMap.TryGetValue(calculatedAllocation.OfferLinePackagingId, out var packagingId))
                {
                    continue;
                }

                batch.Allocations.Add(new OfferDeliveryAllocation
                {
                    Id = Guid.NewGuid(),
                    OfferLineId = lineId,
                    OfferLinePackagingId = packagingId,
                    MaterialId = calculatedAllocation.MaterialId,
                    PackageTypeId = calculatedAllocation.PackageTypeId,
                    PackageTypeName = calculatedAllocation.PackageTypeName,
                    PackageTypeNameAr = calculatedAllocation.PackageTypeNameAr,
                    WeightPerPackageKg = calculatedAllocation.WeightPerPackageKg,
                    Packages = calculatedAllocation.Packages,
                    TotalWeightKg = calculatedAllocation.TotalWeightKg
                });
            }

            offer.DeliveryBatches.Add(batch);
        }
    }

    private void RemoveOfferChildren(Offer offer)
    {
        var allocations = offer.DeliveryBatches.SelectMany(batch => batch.Allocations).ToList();
        _deliveryAllocations.RemoveRange(allocations);

        var batches = offer.DeliveryBatches.ToList();
        _deliveryBatches.RemoveRange(batches);

        var packagingRows = offer.Lines.SelectMany(line => line.Packaging).ToList();
        _offerLinePackagings.RemoveRange(packagingRows);

        var lines = offer.Lines.ToList();
        _offerLines.RemoveRange(lines);
    }

    private async Task MarkNewChildrenAsAddedAsync(Offer offer)
    {
        await _offerLines.AddRangeAsync(offer.Lines);
        await _deliveryBatches.AddRangeAsync(offer.DeliveryBatches);
    }

    private async Task<int> LegacyMaxAsync(CancellationToken cancellationToken)
    {
        var max = await _offers.GetAll().AsNoTracking()
            .MaxAsync(o => (int?)o.SerialNumber, cancellationToken) ?? 0;
        var references = await _offers.GetAll().AsNoTracking()
            .Select(o => o.Reference)
            .ToListAsync(cancellationToken);
        foreach (var reference in references)
        {
            if (ReferenceRules.TryGetSequence(reference, out var parsed) && parsed > max)
                max = parsed;
        }
        return max;
    }

    private async Task<bool> IsFreshInstallAsync(CancellationToken cancellationToken)
    {
        if (await _offers.GetAll().AsNoTracking().AnyAsync(cancellationToken))
            return false;
        if (_sequences == null)
            return true;

        // Any counter or released row across any year means this kind is no longer a fresh install.
        return !await _sequences.HasCounterAsync(DocumentKind.Offer, cancellationToken);
    }

    private async Task EnsureAdminOverrideAsync(bool isOverride, Guid userId, CancellationToken cancellationToken)
    {
        if (isOverride && !await IsAdminAsync(userId, cancellationToken))
        {
            throw new ForbiddenException("Only administrators can override workflow locks.", "admin.override_required");
        }
    }

    private async Task<bool> IsAdminAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (_users == null) return false;
        var role = await _users.GetAll().AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => (UserRole?)u.Role)
            .FirstOrDefaultAsync(cancellationToken);
        return role == UserRole.Admin;
    }

    private async Task<(Guid? UserId, UserRole? Role)> ResolveCallerAsync(
        Guid? currentUserId,
        CancellationToken cancellationToken)
    {
        var effectiveId = currentUserId ?? _actor?.UserId;
        if (!effectiveId.HasValue || _users == null)
        {
            return (effectiveId, null);
        }

        var role = await _users.GetAll().AsNoTracking()
            .Where(u => u.Id == effectiveId.Value)
            .Select(u => (UserRole?)u.Role)
            .FirstOrDefaultAsync(cancellationToken);
        return (effectiveId, role);
    }

    private async Task<string> GetUserNameAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (_users is not null)
        {
            var fullName = await _users.GetAll().AsNoTracking()
                .Where(u => u.Id == userId)
                .Select(u => u.FullName)
                .FirstOrDefaultAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(fullName))
            {
                return fullName;
            }
        }

        return _actor?.DisplayName ?? "System";
    }

    private void PublishCreatedAsync(Offer offer)
    {
        _cache.Invalidate(CacheRegions.Offers);
        _publisher.PublishInBackground(NotificationEventFactory.Create(
            _actor,
            NotificationTypes.OfferCreated,
            "offer",
            offer.Id,
            offer.Reference));
    }

    private static bool IsValidStatusTransition(OfferStatus current, OfferStatus next)
    {
        if (current == next)
        {
            return true;
        }

        return (current, next) switch
        {
            (OfferStatus.Draft, OfferStatus.Issued) => true,
            (OfferStatus.Issued, OfferStatus.Accepted) => true,
            (OfferStatus.Issued, OfferStatus.Rejected) => true,
            _ => false
        };
    }

    private static void ThrowIfInvalid(OfferCalculateResponseDto calculation)
    {
        if (calculation.ValidationErrors.Count > 0)
        {
            throw new OfferValidationException(
                calculation.ValidationErrors,
                calculation.ValidationWarnings);
        }
    }

    private static OfferDocumentDto? ParseDocument(string? snapshotJson)
    {
        if (string.IsNullOrWhiteSpace(snapshotJson) || snapshotJson == "{}")
        {
            return null;
        }

        try
        {
            var document = JsonSerializer.Deserialize<OfferDocumentDto>(snapshotJson, SnapshotJsonOptions);
            if (document == null)
            {
                return null;
            }

            // Snapshots saved before UOM existed keep rendering in kg with quantity = weight.
            foreach (var item in document.Items)
            {
                item.Uom = OfferUnitOfMeasure.Normalize(item.Uom);
                if (item.Quantity == 0m)
                {
                    item.Quantity = item.QuantityKg;
                }
            }

            return document;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ScopeIdempotencyKey(Guid userId, string? key)
    {
        var trimmed = key?.Trim();
        if (string.IsNullOrEmpty(trimmed)) return null;

        // Scoping by owner prevents one user's key from returning another user's offer.
        var scoped = $"{userId:N}:{trimmed}";
        if (scoped.Length > 200)
        {
            throw new ValidationException("Idempotency-Key is too long.");
        }

        return scoped;
    }

    private static JsonSerializerOptions CreateSnapshotJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }
}
