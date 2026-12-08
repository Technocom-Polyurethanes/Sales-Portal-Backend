using sales_portal.core.DTOs;

namespace sales_portal.core.IService;

/// <summary>Admin announcements: broadcast, read receipts and marking them read.</summary>
public interface IAnnouncementService
{
    Task<AnnouncementListDto> ListAsync(
        Guid me, DateTimeOffset? before, int limit, CancellationToken cancellationToken);

    Task MarkReadAsync(
        Guid me, AnnouncementReadRequestDto request, CancellationToken cancellationToken);

    Task<AnnouncementDto> CreateAsync(
        Guid adminId, CreateAnnouncementDto dto, CancellationToken cancellationToken);

    Task<AnnouncementReceiptsDto> GetReceiptsAsync(
        Guid announcementId, CancellationToken cancellationToken);
}
