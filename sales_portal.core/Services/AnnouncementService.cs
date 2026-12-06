using Microsoft.EntityFrameworkCore;
using sales_portal.core.Chat;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.IService;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;

namespace sales_portal.core.Services;

/// <summary>
/// Announcements are an admin broadcast to every active user. Receipts are created at send
/// time so "Seen by X of Y" is exact even for users who were offline.
/// </summary>
public class AnnouncementService : IAnnouncementService
{
    public const int MaxBodyLength = 4000;

    private readonly IRepository<Announcement> _announcements;
    private readonly IRepository<User> _users;
    private readonly IRepository<ChatAttachment> _attachments;
    private readonly IAnnouncementStore _store;
    private readonly IChatNotifier _notifier;

    public AnnouncementService(
        IRepository<Announcement> announcements,
        IRepository<User> users,
        IRepository<ChatAttachment> attachments,
        IAnnouncementStore store,
        IChatNotifier? notifier = null)
    {
        _announcements = announcements;
        _users = users;
        _attachments = attachments;
        _store = store;
        _notifier = notifier ?? NoChatNotifier.Instance;
    }

    public async Task<AnnouncementListDto> ListAsync(
        Guid me, DateTimeOffset? before, int limit, CancellationToken cancellationToken)
    {
        limit = Math.Clamp(limit, 1, 100);

        // Users created later only see announcements newer than their account.
        var myCreatedAt = (await _users.GetAll().AsNoTracking()
            .Where(user => user.Id == me)
            .Select(user => user.CreatedAt)
            .FirstAsync(cancellationToken));

        var query = _announcements.GetAll().AsNoTracking()
            .Where(announcement => announcement.CreatedAt >= myCreatedAt);
        if (before is { } beforeDate)
        {
            query = query.Where(announcement => announcement.CreatedAt < beforeDate);
        }

        var announcements = await query
            .OrderByDescending(announcement => announcement.CreatedAt)
            .Take(limit)
            .ToListAsync(cancellationToken);

        var ids = announcements.Select(item => item.Id).ToList();
        var receipts = ids.Count == 0
            ? new List<AnnouncementReceipt>()
            : await _store.GetForUserAsync(me, ids, cancellationToken);
        var receiptByAnnouncement = receipts.ToDictionary(receipt => receipt.AnnouncementId);

        var authorIds = announcements.Select(item => item.AuthorId).Distinct().ToList();
        var authors = await _users.GetAll().AsNoTracking()
            .Where(user => authorIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, cancellationToken);

        var attachmentIds = announcements
            .Where(item => item.AttachmentId is not null)
            .Select(item => item.AttachmentId!.Value)
            .Distinct()
            .ToList();
        var attachments = attachmentIds.Count == 0
            ? new Dictionary<Guid, ChatAttachment>()
            : await _attachments.GetAll().AsNoTracking()
                .Where(attachment => attachmentIds.Contains(attachment.Id))
                .ToDictionaryAsync(attachment => attachment.Id, cancellationToken);

        if (ids.Count > 0)
        {
            // Fetching the list is what "delivered" means for an announcement.
            await _store.MarkDeliveredAsync(me, ids, DateTimeOffset.UtcNow, cancellationToken);
        }

        var items = announcements.Select(announcement =>
        {
            authors.TryGetValue(announcement.AuthorId, out var author);
            ChatAttachmentDto? attachment = null;
            if (announcement.AttachmentId is { } attachmentId &&
                attachments.TryGetValue(attachmentId, out var stored))
            {
                attachment = ChatService.MapAttachment(stored);
            }

            receiptByAnnouncement.TryGetValue(announcement.Id, out var receipt);
            return new AnnouncementDto
            {
                Id = announcement.Id,
                Author = new ChatPeerDto
                {
                    Id = announcement.AuthorId,
                    FullName = author?.FullName ?? string.Empty,
                    Role = author?.Role.ToString() ?? string.Empty,
                    Initials = author?.Initials ?? string.Empty
                },
                Body = announcement.Body,
                Attachment = attachment,
                CreatedAt = announcement.CreatedAt,
                ReadAt = receipt?.ReadAt
            };
        }).ToList();

        return new AnnouncementListDto
        {
            Items = items,
            UnreadCount = await _store.CountUnreadAsync(me, cancellationToken)
        };
    }

    public async Task MarkReadAsync(
        Guid me, AnnouncementReadRequestDto request, CancellationToken cancellationToken)
    {
        if (request.Ids is not { Count: > 0 } && request.UpToCreatedAt is null)
        {
            throw new ChatException(400, "chat.unknown", "Provide ids or upToCreatedAt.");
        }

        var now = DateTimeOffset.UtcNow;
        await _store.MarkReadAsync(me, request.Ids, request.UpToCreatedAt, now, cancellationToken);

        // Live "Seen by" for the author; only when the client named the announcements.
        if (request.Ids is { Count: > 0 } ids)
        {
            var authors = await _announcements.GetAll().AsNoTracking()
                .Where(announcement => ids.Contains(announcement.Id))
                .Select(announcement => new { announcement.Id, announcement.AuthorId })
                .ToListAsync(cancellationToken);

            foreach (var item in authors)
            {
                await _notifier.AnnouncementReceiptAsync(
                    item.AuthorId, item.Id, me, "read", now, cancellationToken);
            }
        }
    }

    public async Task<AnnouncementDto> CreateAsync(
        Guid adminId, CreateAnnouncementDto dto, CancellationToken cancellationToken)
    {
        var body = dto.Body?.Trim() ?? string.Empty;
        if (body.Length == 0)
        {
            throw new ChatException(400, "chat.empty_message", "The announcement is empty.");
        }

        if (body.Length > MaxBodyLength)
        {
            throw new ChatException(400, "chat.message_too_long",
                $"An announcement may be at most {MaxBodyLength} characters.");
        }

        ChatAttachment? attachment = null;
        if (dto.AttachmentId is { } attachmentId)
        {
            attachment = await _attachments.GetAll()
                .FirstOrDefaultAsync(item => item.Id == attachmentId, cancellationToken);

            if (attachment is null || attachment.UploaderId != adminId ||
                attachment.PurgedAt is not null ||
                attachment.Status != ChatAttachmentStatus.Pending ||
                attachment.Scope != ChatAttachmentScope.Chat)
            {
                throw new ChatException(404, "chat.attachment_not_found", "The attachment was not found.");
            }
        }

        var announcement = new Announcement
        {
            AuthorId = adminId,
            Body = body,
            AttachmentId = attachment?.Id
        };
        await _announcements.AddAsync(announcement);

        if (attachment is not null)
        {
            attachment.Scope = ChatAttachmentScope.Announcement;
            attachment.Status = ChatAttachmentStatus.Attached;
            _attachments.Update(attachment);
        }

        await _announcements.SaveChangesAsync(cancellationToken);

        var activeUserIds = await _users.GetAll().AsNoTracking()
            .Where(user => user.IsActive)
            .Select(user => user.Id)
            .ToListAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        await _store.AddReceiptsAsync(activeUserIds.Select(userId => new AnnouncementReceipt
        {
            AnnouncementId = announcement.Id,
            UserId = userId
        }), cancellationToken);

        var author = await _users.GetAll().AsNoTracking()
            .FirstAsync(user => user.Id == adminId, cancellationToken);
        var result = new AnnouncementDto
        {
            Id = announcement.Id,
            Author = new ChatPeerDto
            {
                Id = author.Id,
                FullName = author.FullName,
                Role = author.Role.ToString(),
                Initials = author.Initials
            },
            Body = announcement.Body,
            Attachment = attachment is null ? null : ChatService.MapAttachment(attachment),
            CreatedAt = announcement.CreatedAt,
            // The author's own receipt is not read at send time.
            ReadAt = null
        };

        await _notifier.AnnouncementCreatedAsync(activeUserIds, result, cancellationToken);
        return result;
    }

    public async Task<AnnouncementReceiptsDto> GetReceiptsAsync(
        Guid announcementId, CancellationToken cancellationToken)
    {
        var announcement = await _announcements.GetAll().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == announcementId, cancellationToken)
            ?? throw new ChatException(404, "chat.announcement_forbidden", "The announcement was not found.");

        var receipts = await _store.GetReceiptsAsync(announcementId, cancellationToken);
        var userIds = receipts.Select(receipt => receipt.UserId).ToList();
        var users = await _users.GetAll().AsNoTracking()
            .Where(user => userIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, cancellationToken);

        var rows = receipts
            .Select(receipt =>
            {
                users.TryGetValue(receipt.UserId, out var user);
                return new AnnouncementReceiptUserDto
                {
                    Id = receipt.UserId,
                    FullName = user?.FullName ?? string.Empty,
                    DeliveredAt = receipt.DeliveredAt,
                    ReadAt = receipt.ReadAt
                };
            })
            .OrderBy(row => row.FullName)
            .ToList();

        return new AnnouncementReceiptsDto
        {
            Total = receipts.Count,
            Delivered = receipts.Count(receipt => receipt.DeliveredAt is not null),
            Read = receipts.Count(receipt => receipt.ReadAt is not null),
            Users = rows
        };
    }
}
