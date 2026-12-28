using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using sales_portal.api.Authorization;
using sales_portal.core.Audit;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.IService;
using sales_portal.domain.Enums;

namespace sales_portal.api.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize]
public class OffersController : ControllerBase
{
    private readonly IOfferService _offerService;
    private readonly IReviewService _reviewService;
    private readonly IAuditContext _audit;

    public OffersController(
        IOfferService offerService,
        IReviewService reviewService,
        IAuditContext audit)
    {
        _offerService = offerService;
        _reviewService = reviewService;
        _audit = audit;
    }

    [NoAudit("Pure calculation; no state changes.")]
    [HttpPost("calculate")]
    [Authorize(Policy = Policies.OffersWrite)]
    public async Task<ActionResult<OfferCalculateResponseDto>> Calculate(
        [FromBody] OfferDraftDto request,
        CancellationToken cancellationToken)
    {
        request.CreatedByUserId ??= CurrentUserId();
        return Ok(await _offerService.CalculateAsync(request, CurrentUserId(), cancellationToken));
    }

    [HttpGet]
    public async Task<ActionResult<PaginatedResultDto<OfferListItemDto>>> GetOffers(
        [FromQuery] OfferQueryParamsDto query,
        CancellationToken cancellationToken)
    {
        return Ok(await _offerService.GetListAsync(query, cancellationToken, CurrentUserId()));
    }

    [HttpGet("next-sequence")]
    [Authorize(Policy = Policies.OffersWrite)]
    public async Task<ActionResult<OfferNextSequenceDto>> GetNextSequence(
        [FromQuery] OfferType? offerType,
        [FromQuery] DateOnly? issueDate,
        CancellationToken cancellationToken)
    {
        if (offerType == null)
        {
            throw new ValidationException("Offer type is required.");
        }

        return Ok(await _offerService.GetNextSequenceAsync(
            offerType.Value,
            CurrentUserId(),
            cancellationToken,
            issueDate));
    }

    [HttpGet("{id:guid}/versions")]
    public async Task<ActionResult<List<OfferListItemDto>>> GetVersions(
        Guid id,
        CancellationToken cancellationToken)
    {
        return Ok(await _offerService.GetVersionsAsync(id, cancellationToken, CurrentUserId()));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<OfferDetailDto>> GetOffer(
        Guid id,
        CancellationToken cancellationToken)
    {
        var offer = await _offerService.GetByIdAsync(id, cancellationToken, CurrentUserId());
        return offer == null ? NotFound() : Ok(offer);
    }

    [Audit(AuditActions.OfferDocumentOpened)]
    [HttpGet("{id:guid}/document")]
    public async Task<ActionResult<OfferDocumentDto>> GetDocument(
        Guid id,
        CancellationToken cancellationToken)
    {
        var document = await _offerService.GetDocumentAsync(id, cancellationToken, CurrentUserId());
        if (document is not null) _audit.SetEntity("offer", id, document.Metadata.Reference);
        return document == null ? NotFound() : Ok(document);
    }

    [Audit(AuditActions.OfferCreated)]
    [HttpPost]
    [Authorize(Policy = Policies.OffersWrite)]
    public async Task<ActionResult<OfferDetailDto>> CreateOffer(
        [FromBody] OfferDraftDto request,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId == null)
        {
            return Unauthorized();
        }

        var offer = await _offerService.CreateAsync(
            request,
            userId.Value,
            cancellationToken,
            IdempotencyKey());
        _audit.SetEntity("offer", offer.Id, offer.Reference);
        return CreatedAtAction(nameof(GetOffer), new { id = offer.Id }, offer);
    }

    [Audit(AuditActions.OfferUpdated)]
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.OffersWrite)]
    public async Task<ActionResult<OfferDetailDto>> UpdateOffer(
        Guid id,
        [FromBody] OfferDraftDto request,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId == null)
        {
            return Unauthorized();
        }

        var offer = await _offerService.UpdateAsync(id, request, userId.Value, cancellationToken);
        if (offer is not null) _audit.SetEntity("offer", offer.Id, offer.Reference);
        return Ok(offer);
    }

    [Audit(AuditActions.OfferRevised)]
    [HttpPost("{id:guid}/revise")]
    [Authorize(Policy = Policies.OffersWrite)]
    public async Task<ActionResult<OfferDetailDto>> ReviseOffer(
        Guid id,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId == null)
        {
            return Unauthorized();
        }

        var offer = await _offerService.ReviseAsync(
            id,
            userId.Value,
            cancellationToken,
            IdempotencyKey());
        _audit.SetEntity("offer", offer.Id, offer.Reference);
        return CreatedAtAction(nameof(GetOffer), new { id = offer.Id }, offer);
    }

    [Audit(AuditActions.OfferStatusChanged)]
    [HttpPatch("{id:guid}/status")]
    [Authorize(Policy = Policies.OffersWrite)]
    public async Task<ActionResult<OfferDetailDto>> UpdateStatus(
        Guid id,
        [FromBody] UpdateOfferStatusDto request,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId == null)
        {
            return Unauthorized();
        }

        // Fetch current offer to get the previous status for audit description
        var currentOffer = await _offerService.GetByIdAsync(id, cancellationToken);
        var previousStatus = currentOffer?.Status;

        var offer = await _offerService.UpdateStatusAsync(id, request, userId.Value, cancellationToken);
        if (offer is not null)
        {
            _audit.SetEntity("offer", offer.Id, offer.Reference);
            if (previousStatus.HasValue && previousStatus.Value != request.Status)
            {
                _audit.SetDescription($"Changed offer status from {previousStatus.Value} to {request.Status}");
            }
            else
            {
                _audit.SetDescription($"Changed offer status to {request.Status}");
            }
        }
        return Ok(offer);
    }

    [Audit(AuditActions.OfferDeleted)]
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.OffersDelete)]
    public async Task<IActionResult> DeleteOffer(
        Guid id,
        CancellationToken cancellationToken)
    {
        var offer = await _offerService.GetByIdAsync(id, cancellationToken, CurrentUserId());
        _audit.SetEntity("offer", id, offer?.Reference);
        return await _offerService.DeleteAsync(id, cancellationToken)
            ? NoContent()
            : NotFound();
    }

    [Audit(AuditActions.OfferSubmittedForReview)]
    [HttpPost("{id:guid}/submit-review")]
    [Authorize(Policy = Policies.OffersWrite)]
    public async Task<ActionResult<OfferDetailDto>> SubmitReview(
        Guid id,
        [FromBody] SubmitReviewRequestDto request,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        return Ok(await _reviewService.SubmitOfferAsync(id, request.ContentRevision, userId.Value, cancellationToken));
    }

    [Audit(AuditActions.OfferReviewWithdrawn)]
    [HttpPost("{id:guid}/withdraw-review")]
    [Authorize(Policy = Policies.OffersWrite)]
    public async Task<ActionResult<OfferDetailDto>> WithdrawReview(
        Guid id,
        [FromBody] WithdrawReviewRequestDto request,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        return Ok(await _reviewService.WithdrawOfferAsync(id, request.ContentRevision, userId.Value, cancellationToken));
    }

    [Audit(AuditActions.OfferReviewApproved)]
    [HttpPost("{id:guid}/review")]
    [Authorize(Policy = Policies.ReviewAct)]
    public async Task<ActionResult<OfferDetailDto>> ReviewOffer(
        Guid id,
        [FromBody] ReviewDecisionRequestDto request,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        return Ok(await _reviewService.ReviewOfferAsync(id, request, userId.Value, cancellationToken));
    }

    [HttpGet("{id:guid}/reviews")]
    public async Task<ActionResult<IReadOnlyList<DocumentReviewDto>>> GetOfferReviews(
        Guid id,
        CancellationToken cancellationToken)
    {
        return Ok(await _reviewService.GetOfferReviewsAsync(id, cancellationToken));
    }

    [Audit(AuditActions.OfferPrinted)]
    [HttpPost("{id:guid}/print")]
    public async Task<ActionResult<PrintOfferResponseDto>> PrintOffer(
        Guid id,
        [FromBody] PrintOfferRequestDto? request,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        return Ok(await _reviewService.AuthorizeOfferPrintAsync(
            id,
            request ?? new PrintOfferRequestDto(),
            userId.Value,
            cancellationToken));
    }

    [Audit(AuditActions.OfferAdminOverride)]
    [HttpPost("{id:guid}/release")]
    [Authorize(Policy = Policies.AdminOverride)]
    public async Task<ActionResult<OfferDetailDto>> ReleaseOffer(
        Guid id,
        [FromBody] ReleaseOfferRequestDto? request,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        return Ok(await _reviewService.ReleaseOfferAsync(id, request?.Reason, userId.Value, cancellationToken));
    }

    [Audit(AuditActions.OfferAdminOverride)]
    [HttpDelete("{id:guid}/release")]
    [Authorize(Policy = Policies.AdminOverride)]
    public async Task<ActionResult<OfferDetailDto>> WithdrawOfferRelease(
        Guid id,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();

        return Ok(await _reviewService.WithdrawOfferReleaseAsync(id, userId.Value, cancellationToken));
    }

    private Guid? CurrentUserId()
    {
        var rawId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(rawId, out var id) ? id : null;
    }

    private string? IdempotencyKey()
    {
        var key = Request.Headers["Idempotency-Key"].ToString();
        return string.IsNullOrWhiteSpace(key) ? null : key;
    }
}
