using sales_portal.core.DTOs;

namespace sales_portal.core.Jobs;

/// <summary>The user-facing side of the queue. Every method is scoped to the caller's own jobs.</summary>
public interface IJobService
{
    Task<List<JobDto>> ListMineAsync(Guid userId, int limit, CancellationToken cancellationToken);

    Task<JobDto?> GetMineAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    Task<JobDto?> CancelAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    Task<JobDto?> RetryAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    Task<JobQueueCounts> CountsAsync(CancellationToken cancellationToken);
}
