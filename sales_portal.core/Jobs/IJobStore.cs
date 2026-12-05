using sales_portal.domain.Models;

namespace sales_portal.core.Jobs;

/// <summary>The current queue, for the admin status screen.</summary>
public sealed record JobQueueCounts(
    int Queued,
    int Running,
    int Retrying,
    int Failed,
    int Succeeded);

/// <summary>
/// The durable store behind the queue. Claiming and every terminal transition are single
/// statements so two API instances can never run the same job at the same time.
/// </summary>
public interface IJobStore
{
    Task<BackgroundJob> EnqueueAsync(
        string type,
        string payload,
        Guid userId,
        string? idempotencyKey,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<BackgroundJob>> ListMineAsync(
        Guid userId,
        int limit,
        CancellationToken cancellationToken);

    /// <summary>Every user's jobs, newest first, with the owner loaded. For the admin list.</summary>
    Task<IReadOnlyList<BackgroundJob>> ListAllAsync(
        string? status,
        int limit,
        CancellationToken cancellationToken);

    Task<BackgroundJob?> GetMineAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken);

    Task<BackgroundJob?> GetAsync(Guid id, CancellationToken cancellationToken);

    Task<bool> RequestCancelAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    Task<BackgroundJob?> RetryAsync(Guid id, Guid userId, CancellationToken cancellationToken);

    Task<BackgroundJob?> ClaimNextAsync(
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<bool> HeartbeatAsync(
        Guid id,
        string workerId,
        DateTimeOffset now,
        TimeSpan lease,
        int? progressPercent,
        string? progressMessage,
        CancellationToken cancellationToken);

    Task<bool> IsCancelRequestedAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Moves a running job to a terminal state and stores its owner notification in the same transaction.</summary>
    Task<IReadOnlyList<Notification>> CompleteAsync(
        Guid id,
        string workerId,
        string status,
        string? resultJson,
        string? errorCode,
        string? errorMessage,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<bool> ScheduleRetryAsync(
        Guid id,
        string workerId,
        DateTimeOffset nextAttemptAt,
        string? errorCode,
        string? errorMessage,
        CancellationToken cancellationToken);

    /// <summary>Releases a job this instance was running when it shut down, so another instance can take it.</summary>
    Task ReleaseAsync(
        Guid id,
        string workerId,
        string errorCode,
        string errorMessage,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>Gracefully releases a running job during shutdown: marks it Retrying with an immediate
    /// next attempt so the next worker picks it up without waiting for lease expiry.</summary>
    Task ReleaseGracefullyAsync(
        Guid id,
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    /// <summary>Returns the age of the oldest queued/retrying job, or null if none.</summary>
    Task<TimeSpan?> GetOldestQueuedAgeAsync(DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Returns the most recent worker heartbeat, or null if no worker has run recently.</summary>
    Task<DateTimeOffset?> GetLastWorkerHeartbeatAsync(CancellationToken cancellationToken);

    Task<int> RecoverAsync(DateTimeOffset now, CancellationToken cancellationToken);

    Task<int> PurgeAsync(DateTimeOffset before, int batchSize, CancellationToken cancellationToken);

    Task<JobQueueCounts> CountsAsync(CancellationToken cancellationToken);

    Task SaveChangesAsync(CancellationToken cancellationToken);
}
