using sales_portal.core.DTOs;
using sales_portal.domain.Models;

namespace sales_portal.core.Jobs;

/// <summary>The user-facing side of the queue. Every method is scoped to the caller's own jobs except ListAllAsync.</summary>
public interface IJobService
{
    Task<List<JobDto>> ListMineAsync(Guid userId, int limit, CancellationToken cancellationToken);

    /// <summary>Every user's jobs for the admin list; the one method here that is not scoped to the caller.</summary>
    Task<List<AdminJobDto>> ListAllAsync(string? status, int limit, CancellationToken cancellationToken);

    Task<JobDto?> GetMineAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    Task<JobDto?> CancelAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    Task<JobDto?> RetryAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    Task<JobQueueCounts> CountsAsync(CancellationToken cancellationToken);

    Task<TimeSpan?> GetOldestQueuedAgeAsync(CancellationToken cancellationToken);

    Task<DateTimeOffset?> GetLastWorkerHeartbeatAsync(CancellationToken cancellationToken);

    Task<BackgroundJob?> AdminRetryAsync(Guid id, CancellationToken cancellationToken);
}
