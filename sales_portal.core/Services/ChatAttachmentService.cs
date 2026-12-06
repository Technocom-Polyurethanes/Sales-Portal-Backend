using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using sales_portal.core.Chat;
using sales_portal.core.Configuration;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.IService;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;

namespace sales_portal.core.Services;

/// <summary>
/// Attachment rules: magic-byte validation, a disk guard, server-generated storage keys, and
/// authorization that returns 404 (never 403) so the existence of a file is not leaked.
/// </summary>
public class ChatAttachmentService : IChatAttachmentService
{
    private readonly IRepository<ChatAttachment> _attachments;
    private readonly IRepository<ChatMessage> _messages;
    private readonly IChatStore _chat;
    private readonly IAnnouncementStore _announcements;
    private readonly IChatFileStore _files;
    private readonly ChatStorageOptions _options;

    public ChatAttachmentService(
        IRepository<ChatAttachment> attachments,
        IRepository<ChatMessage> messages,
        IChatStore chat,
        IAnnouncementStore announcements,
        IChatFileStore files,
        IOptions<ChatStorageOptions> options)
    {
        _attachments = attachments;
        _messages = messages;
        _chat = chat;
        _announcements = announcements;
        _files = files;
        _options = options.Value;
    }

    public async Task<ChatAttachmentDto> UploadAsync(
        Guid me, Stream content, long length, string fileName, string? declaredContentType,
        Stream? thumbnail, long thumbnailLength, int? width, int? height,
        CancellationToken cancellationToken)
    {
        if (length <= 0)
        {
            throw new ChatException(400, "chat.attachment_invalid", "The file is empty.");
        }

        if (length > ChatFileTypes.MaxFileBytes)
        {
            throw new ChatException(413, "chat.attachment_too_large", "The file is larger than 10 MB.");
        }

        if (_files.AvailableFreeBytes < _options.MinFreeDiskBytes)
        {
            throw new ChatException(507, "chat.storage_full",
                "The server is low on disk space; text messages still work.");
        }

        var source = content;
        if (!content.CanSeek)
        {
            var buffer = new MemoryStream();
            await content.CopyToAsync(buffer, cancellationToken);
            buffer.Position = 0;
            source = buffer;
        }

        try
        {
            var header = new byte[ChatFileTypes.HeaderBytes];
            var read = await source.ReadAsync(header, cancellationToken);
            source.Position = 0;

            var detected = ChatFileTypes.Detect(header.AsSpan(0, read), fileName)
                ?? throw new ChatException(415, "chat.attachment_type_not_allowed",
                    "This file type is not allowed.");

            ChatFileTypes.Detected? thumbnailType = null;
            if (thumbnail is not null)
            {
                if (thumbnailLength <= 0 || thumbnailLength > ChatFileTypes.MaxThumbnailBytes)
                {
                    throw new ChatException(413, "chat.attachment_too_large",
                        "The thumbnail is larger than 60 KB.");
                }

                var thumbnailHeader = new byte[ChatFileTypes.HeaderBytes];
                var thumbnailRead = await thumbnail.ReadAsync(thumbnailHeader, cancellationToken);
                if (thumbnail.CanSeek) thumbnail.Position = 0;
                thumbnailType = ChatFileTypes.DetectImage(thumbnailHeader.AsSpan(0, thumbnailRead))
                    ?? throw new ChatException(415, "chat.attachment_type_not_allowed",
                        "The thumbnail must be a JPEG, PNG, GIF or WebP image.");
            }

            var now = DateTimeOffset.UtcNow;
            var storageKey = $"{now:yyyy}/{now:MM}/{Guid.NewGuid():N}";
            await _files.SaveAsync(storageKey, source, cancellationToken);

            try
            {
                if (thumbnail is not null)
                {
                    await _files.SaveAsync(storageKey + ".thumb", thumbnail, cancellationToken);
                }

                var attachment = new ChatAttachment
                {
                    UploaderId = me,
                    FileName = ChatFileTypes.SanitizeFileName(fileName),
                    ContentType = detected.ContentType,
                    SizeBytes = length,
                    Kind = detected.Kind,
                    Width = detected.Kind == ChatAttachmentKind.Image ? width : null,
                    Height = detected.Kind == ChatAttachmentKind.Image ? height : null,
                    HasThumbnail = thumbnailType is not null,
                    Status = ChatAttachmentStatus.Pending,
                    Scope = ChatAttachmentScope.Chat,
                    StorageKey = storageKey
                };

                await _attachments.AddAsync(attachment);
                await _attachments.SaveChangesAsync(cancellationToken);
                return ChatService.MapAttachment(attachment);
            }
            catch
            {
                // The row did not persist: the bytes must not stay behind.
                await _files.DeleteAsync(storageKey, cancellationToken);
                throw;
            }
        }
        finally
        {
            if (!ReferenceEquals(source, content)) await source.DisposeAsync();
        }
    }

    public async Task<ChatAttachmentFileDto> OpenAsync(
        Guid me, Guid attachmentId, bool thumbnail, CancellationToken cancellationToken)
    {
        var attachment = await _attachments.GetAll().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == attachmentId, cancellationToken)
            ?? throw NotFound();

        var allowed = await IsAllowedAsync(attachment, me, cancellationToken);
        if (!allowed) throw NotFound();

        if (attachment.PurgedAt is not null) throw Purged();

        var key = thumbnail ? attachment.StorageKey + ".thumb" : attachment.StorageKey;
        if (thumbnail && !attachment.HasThumbnail) throw NotFound();

        var stream = await _files.OpenReadAsync(key, cancellationToken) ?? throw Purged();

        var contentType = attachment.ContentType;
        var inline = attachment.Kind == ChatAttachmentKind.Image;
        if (thumbnail)
        {
            // Thumbnails have no column of their own; sniff the short file instead.
            var header = new byte[ChatFileTypes.HeaderBytes];
            var read = await stream.ReadAsync(header, cancellationToken);
            stream.Position = 0;
            var detected = ChatFileTypes.DetectImage(header.AsSpan(0, read));
            if (detected is { } image) contentType = image.ContentType;
            inline = true;
        }

        return new ChatAttachmentFileDto
        {
            Content = stream,
            ContentType = contentType,
            FileName = attachment.FileName,
            Inline = inline
        };
    }

    private async Task<bool> IsAllowedAsync(
        ChatAttachment attachment, Guid me, CancellationToken cancellationToken)
    {
        if (attachment.UploaderId == me && attachment.Status == ChatAttachmentStatus.Pending)
        {
            return true;
        }

        if (attachment.Scope == ChatAttachmentScope.Announcement)
        {
            return await _announcements.IsRecipientOfAttachmentAsync(me, attachment.Id, cancellationToken);
        }

        var conversationIds = await _messages.GetAll().AsNoTracking()
            .Where(message => message.AttachmentId == attachment.Id)
            .Select(message => message.ConversationId)
            .Distinct()
            .ToListAsync(cancellationToken);

        foreach (var conversationId in conversationIds)
        {
            if (await _chat.FindParticipantAsync(conversationId, me, cancellationToken) is not null)
            {
                return true;
            }
        }

        return false;
    }

    public async Task<int> CleanupPendingAsync(
        DateTimeOffset olderThan, CancellationToken cancellationToken)
    {
        var stale = await _attachments.GetAll()
            .Where(attachment => attachment.Status == ChatAttachmentStatus.Pending &&
                                 attachment.PurgedAt == null &&
                                 attachment.CreatedAt < olderThan)
            .ToListAsync(cancellationToken);

        foreach (var attachment in stale)
        {
            await _files.DeleteAsync(attachment.StorageKey, cancellationToken);
            _attachments.Remove(attachment);
        }

        if (stale.Count > 0) await _attachments.SaveChangesAsync(cancellationToken);
        return stale.Count;
    }

    private static ChatException NotFound() =>
        new(404, "chat.attachment_not_found", "The attachment was not found.");

    private static ChatException Purged() =>
        new(410, "chat.attachment_purged", "The file was removed to free up storage.");
}
