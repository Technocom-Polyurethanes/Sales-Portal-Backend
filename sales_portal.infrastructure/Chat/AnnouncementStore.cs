using Microsoft.EntityFrameworkCore;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;

namespace sales_portal.infrastructure.Chat;

/// <summary>Receipt queries for announcements (composite key, so plain EF instead of a repository).</summary>
public sealed class AnnouncementStore : IAnnouncementStore
{
    private readonly AppDbContext _db;

    public AnnouncementStore(AppDbContext db) => _db = db;

    public async Task AddReceiptsAsync(
        IEnumerable<AnnouncementReceipt> receipts, CancellationToken cancellationToken = default)
    {
        _db.AnnouncementReceipts.AddRange(receipts);
        await _db.SaveChangesAsync(cancellationToken);
    }

    public Task<AnnouncementReceipt?> FindAsync(
        Guid announcementId, Guid userId, CancellationToken cancellationToken = default) =>
        _db.AnnouncementReceipts.AsNoTracking()
            .FirstOrDefaultAsync(
                receipt => receipt.AnnouncementId == announcementId && receipt.UserId == userId,
                cancellationToken);

    public async Task<List<AnnouncementReceipt>> GetForUserAsync(
        Guid userId, IReadOnlyCollection<Guid> announcementIds, CancellationToken cancellationToken = default) =>
        await _db.AnnouncementReceipts.AsNoTracking()
            .Where(receipt => receipt.UserId == userId && announcementIds.Contains(receipt.AnnouncementId))
            .ToListAsync(cancellationToken);

    public Task<int> CountUnreadAsync(Guid userId, CancellationToken cancellationToken = default) =>
        _db.AnnouncementReceipts.CountAsync(
            receipt => receipt.UserId == userId && receipt.ReadAt == null, cancellationToken);

    public async Task<int> MarkDeliveredAsync(
        Guid userId, IReadOnlyCollection<Guid> announcementIds, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var receipts = await _db.AnnouncementReceipts
            .Where(receipt => receipt.UserId == userId &&
                              announcementIds.Contains(receipt.AnnouncementId) &&
                              receipt.DeliveredAt == null)
            .ToListAsync(cancellationToken);

        foreach (var receipt in receipts) receipt.DeliveredAt = now;
        await _db.SaveChangesAsync(cancellationToken);
        return receipts.Count;
    }

    public async Task<int> MarkReadAsync(
        Guid userId, IReadOnlyCollection<Guid>? ids, DateTimeOffset? upToCreatedAt, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var query = from receipt in _db.AnnouncementReceipts
                    join announcement in _db.Announcements on receipt.AnnouncementId equals announcement.Id
                    where receipt.UserId == userId && receipt.ReadAt == null
                    select new { Receipt = receipt, Announcement = announcement };

        if (ids is { Count: > 0 })
        {
            query = query.Where(row => ids.Contains(row.Receipt.AnnouncementId));
        }
        else if (upToCreatedAt is { } upTo)
        {
            query = query.Where(row => row.Announcement.CreatedAt <= upTo);
        }

        var rows = await query.ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            row.Receipt.DeliveredAt ??= now;
            row.Receipt.ReadAt = now;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return rows.Count;
    }

    public async Task<List<AnnouncementReceipt>> GetReceiptsAsync(
        Guid announcementId, CancellationToken cancellationToken = default) =>
        await _db.AnnouncementReceipts.AsNoTracking()
            .Where(receipt => receipt.AnnouncementId == announcementId)
            .ToListAsync(cancellationToken);

    public Task<bool> IsRecipientOfAttachmentAsync(
        Guid userId, Guid attachmentId, CancellationToken cancellationToken = default) =>
        (from receipt in _db.AnnouncementReceipts
         join announcement in _db.Announcements on receipt.AnnouncementId equals announcement.Id
         where receipt.UserId == userId && announcement.AttachmentId == attachmentId
         select receipt.AnnouncementId).AnyAsync(cancellationToken);
}
