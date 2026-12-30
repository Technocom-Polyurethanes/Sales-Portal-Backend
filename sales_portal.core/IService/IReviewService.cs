using sales_portal.core.DTOs;

namespace sales_portal.core.IService;

public interface IReviewService
{
    Task<OfferDetailDto> SubmitOfferAsync(Guid offerId, int contentRevision, Guid actorUserId, CancellationToken cancellationToken);
    Task<OfferDetailDto> WithdrawOfferAsync(Guid offerId, int contentRevision, Guid actorUserId, CancellationToken cancellationToken);
    Task<OfferDetailDto> ReviewOfferAsync(Guid offerId, ReviewDecisionRequestDto dto, Guid actorUserId, CancellationToken cancellationToken);
    Task<IReadOnlyList<DocumentReviewDto>> GetOfferReviewsAsync(Guid offerId, CancellationToken cancellationToken);
    Task<PrintOfferResponseDto> AuthorizeOfferPrintAsync(Guid offerId, PrintOfferRequestDto dto, Guid actorUserId, CancellationToken cancellationToken);
    Task<OfferDetailDto> ReleaseOfferAsync(Guid offerId, string? reason, Guid adminUserId, CancellationToken cancellationToken);
    Task<OfferDetailDto> WithdrawOfferReleaseAsync(Guid offerId, Guid adminUserId, CancellationToken cancellationToken);
    Task<PaginatedResultDto<ReviewQueueItemDto>> GetQueueAsync(ReviewQueueQueryDto query, Guid actorUserId, CancellationToken cancellationToken);
    Task<ReviewSummaryDto> GetSummaryAsync(Guid actorUserId, CancellationToken cancellationToken);
}
