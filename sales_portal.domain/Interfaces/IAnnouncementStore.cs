using sales_portal.domain.Models;

namespace sales_portal.domain.Interfaces;

/// <summary>
/// Announcement receipts are a composite-key join table, so they cannot go through
/// <see cref="IRepository{T}"/>. These are the reads and range updates the announcement feature needs.
/// </summary>
public interface IAnnouncementStore
{
    Task AddReceiptsAsync(IEnumerable<AnnouncementReceipt> receipts, CancellationToken cancellationToken = default);

    Task<AnnouncementReceipt?> FindAsync(
        Guid announcementId, Guid userId, CancellationToken cancellationToken = default);

    Task<List<AnnouncementReceipt>> GetForUserAsync(
        Guid userId, IReadOnlyCollection<Guid> announcementIds, CancellationToken cancellationToken = default);

    Task<int> CountUnreadAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<int> MarkDeliveredAsync(
        Guid userId, IReadOnlyCollection<Guid> announcementIds, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<int> MarkReadAsync(
        Guid userId, IReadOnlyCollection<Guid>? ids, DateTimeOffset? upToCreatedAt, DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<List<AnnouncementReceipt>> GetReceiptsAsync(
        Guid announcementId, CancellationToken cancellationToken = default);

    Task<bool> IsRecipientOfAttachmentAsync(
        Guid userId, Guid attachmentId, CancellationToken cancellationToken = default);
}
