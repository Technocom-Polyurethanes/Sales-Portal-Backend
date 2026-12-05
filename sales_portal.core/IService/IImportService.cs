using sales_portal.core.DTOs;

namespace sales_portal.core.IService;

public interface IImportService
{
    Task<ImportTemplateDto> GetTemplateAsync(string type, CancellationToken cancellationToken);

    Task<ImportPreviewDto> PreviewAsync(
        string type,
        Stream content,
        string fileName,
        long length,
        Guid? userId,
        CancellationToken cancellationToken);

    Task<ImportCommitResultDto> CommitAsync(Guid importId, CancellationToken cancellationToken);

    Task<ImportCommitResultDto> CommitAsync(Guid importId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Queues the commit as a durable job and returns the job handle.</summary>
    Task<JobAcceptedDto> QueueCommitAsync(Guid importId, Guid userId, CancellationToken cancellationToken);

    /// <summary>The whole commit in one transaction. A crash mid-way rolls back and the job restarts from zero.</summary>
    Task<ImportCommitResultDto> CommitCoreAsync(Guid importId, CancellationToken cancellationToken);

    Task<PaginatedResultDto<ImportHistoryItemDto>> GetHistoryAsync(
        int page,
        int pageSize,
        CancellationToken cancellationToken);
}
