using sales_portal.core.DTOs;
using sales_portal.domain.Enums;

namespace sales_portal.core.IService;

public interface IOfferService
{
    Task<OfferCalculateResponseDto> CalculateAsync(OfferDraftDto draft, Guid? currentUserId, CancellationToken cancellationToken);
    Task<PaginatedResultDto<OfferListItemDto>> GetListAsync(OfferQueryParamsDto query, CancellationToken cancellationToken, Guid? currentUserId = null);
    Task<OfferDetailDto?> GetByIdAsync(Guid id, CancellationToken cancellationToken, Guid? currentUserId = null);
    Task<OfferDocumentDto?> GetDocumentAsync(Guid id, CancellationToken cancellationToken, Guid? currentUserId = null);
    Task<List<OfferListItemDto>> GetVersionsAsync(Guid id, CancellationToken cancellationToken, Guid? currentUserId = null);
    Task<OfferNextSequenceDto> GetNextSequenceAsync(OfferType offerType, Guid? currentUserId, CancellationToken cancellationToken, DateOnly? issueDate = null);
    Task ValidateForIssueAsync(Guid id, CancellationToken cancellationToken);
    Task<OfferDetailDto> CreateAsync(OfferDraftDto draft, Guid currentUserId, CancellationToken cancellationToken, string? idempotencyKey = null);
    Task<OfferDetailDto> UpdateAsync(Guid id, OfferDraftDto draft, Guid currentUserId, CancellationToken cancellationToken);
    Task<OfferDetailDto> ReviseAsync(Guid id, Guid currentUserId, CancellationToken cancellationToken, string? idempotencyKey = null);
    Task<OfferDetailDto> UpdateStatusAsync(Guid id, UpdateOfferStatusDto dto, Guid currentUserId, CancellationToken cancellationToken);
    Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken);
}
