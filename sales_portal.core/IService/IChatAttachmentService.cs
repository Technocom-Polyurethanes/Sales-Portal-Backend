using sales_portal.core.DTOs;

namespace sales_portal.core.IService;

/// <summary>Upload, authorised download and pending-file cleanup for chat attachments.</summary>
public interface IChatAttachmentService
{
    Task<ChatAttachmentDto> UploadAsync(
        Guid me, Stream content, long length, string fileName, string? declaredContentType,
        Stream? thumbnail, long thumbnailLength, int? width, int? height,
        CancellationToken cancellationToken);

    Task<ChatAttachmentFileDto> OpenAsync(
        Guid me, Guid attachmentId, bool thumbnail, CancellationToken cancellationToken);

    /// <summary>Deletes pending uploads older than <paramref name="olderThan"/> and their files.</summary>
    Task<int> CleanupPendingAsync(DateTimeOffset olderThan, CancellationToken cancellationToken);
}
