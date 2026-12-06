using sales_portal.core.DTOs;

namespace sales_portal.core.IService;

/// <summary>Admin-only chat storage overview and attachment purge jobs.</summary>
public interface IChatStorageService
{
    Task<ChatStorageStatsDto> GetStatsAsync(CancellationToken cancellationToken);

    Task<ChatPurgePreviewDto> PreviewAsync(
        ChatPurgeCriteriaDto criteria, CancellationToken cancellationToken);

    Task<ChatPurgeJobDto> StartPurgeAsync(
        Guid adminId, ChatPurgeRequestDto request, CancellationToken cancellationToken);

    Task<ChatPurgeJobDto?> GetJobAsync(Guid jobId, CancellationToken cancellationToken);

    /// <summary>
    /// Claims the oldest queued or running job and processes it in batches. A running job left by
    /// a crash resumes here; the files are deleted before their rows are marked purged.
    /// </summary>
    Task RunPendingJobAsync(CancellationToken cancellationToken);
}
