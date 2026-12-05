using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using sales_portal.core.Configuration;
using sales_portal.core.Exceptions;
using sales_portal.core.Jobs;
using sales_portal.core.Notifications;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;

namespace sales_portal.infrastructure.Jobs;

/// <summary>
/// Postgres is the queue. Claiming is one UPDATE with FOR UPDATE SKIP LOCKED, so any number of
/// API instances can poll without handing the same job to two of them.
/// </summary>
public sealed class BackgroundJobStore : IJobStore
{
    private readonly AppDbContext _db;
    private readonly JobOptions _options;

    public BackgroundJobStore(AppDbContext db, IOptions<JobOptions> options)
    {
        _db = db;
        _options = options.Value;
    }

    public async Task<BackgroundJob> EnqueueAsync(
        string type,
        string payload,
        Guid userId,
        string? idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            var existing = await _db.BackgroundJobs
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    job => job.CreatedByUserId == userId
                        && job.Type == type
                        && job.IdempotencyKey == idempotencyKey,
                    cancellationToken);
            if (existing is not null) return existing;
        }

        var active = await _db.BackgroundJobs.CountAsync(
            job => job.CreatedByUserId == userId
                && job.Status != JobStatuses.Succeeded
                && job.Status != JobStatuses.Failed
                && job.Status != JobStatuses.Cancelled,
            cancellationToken);

        if (active >= _options.MaxQueueDepthPerUser)
        {
            throw new QueueFullException(
                "Too many unfinished jobs. Wait for one to finish and try again.");
        }

        var now = DateTimeOffset.UtcNow;
        var job = new BackgroundJob
        {
            Type = type,
            Status = JobStatuses.Queued,
            Payload = payload,
            IdempotencyKey = idempotencyKey,
            CreatedByUserId = userId,
            MaxAttempts = _options.MaxAttempts,
            QueuedAt = now,
            NextAttemptAt = now
        };

        _db.BackgroundJobs.Add(job);
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
            return job;
        }
        catch (DbUpdateException) when (!string.IsNullOrWhiteSpace(idempotencyKey))
        {
            // Another request won the unique index; return the job it created.
            _db.ChangeTracker.Clear();
            return await _db.BackgroundJobs
                .AsNoTracking()
                .FirstAsync(
                    existing => existing.CreatedByUserId == userId
                        && existing.Type == type
                        && existing.IdempotencyKey == idempotencyKey,
                    cancellationToken);
        }
    }

    public Task<IReadOnlyList<BackgroundJob>> ListMineAsync(
        Guid userId,
        int limit,
        CancellationToken cancellationToken) =>
        ListAsync(
            _db.BackgroundJobs
                .AsNoTracking()
                .Where(job => job.CreatedByUserId == userId)
                .OrderByDescending(job => job.CreatedAt)
                .Take(limit),
            cancellationToken);

    public Task<IReadOnlyList<BackgroundJob>> ListAllAsync(
        string? status,
        int limit,
        CancellationToken cancellationToken)
    {
        IQueryable<BackgroundJob> query = _db.BackgroundJobs
            .AsNoTracking()
            .Include(job => job.CreatedByUser);

        if (status is not null)
        {
            query = query.Where(job => job.Status == status);
        }

        return ListAsync(
            query.OrderByDescending(job => job.CreatedAt).Take(limit),
            cancellationToken);
    }

    private static async Task<IReadOnlyList<BackgroundJob>> ListAsync(
        IQueryable<BackgroundJob> query,
        CancellationToken cancellationToken) =>
        await query.ToListAsync(cancellationToken);

    public Task<BackgroundJob?> GetMineAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken) =>
        _db.BackgroundJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(job => job.Id == id && job.CreatedByUserId == userId, cancellationToken);

    public Task<BackgroundJob?> GetAsync(
        Guid id,
        CancellationToken cancellationToken) =>
        _db.BackgroundJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(job => job.Id == id, cancellationToken);

    public async Task<bool> RequestCancelAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var job = await _db.BackgroundJobs.FirstOrDefaultAsync(
            row => row.Id == id && row.CreatedByUserId == userId,
            cancellationToken);

        if (job is null || JobStatuses.IsTerminal(job.Status))
        {
            await transaction.RollbackAsync(cancellationToken);
            return false;
        }

        job.CancelRequested = true;
        if (job.Status is JobStatuses.Queued or JobStatuses.Retrying)
        {
            var now = DateTimeOffset.UtcNow;
            job.Status = JobStatuses.Cancelled;
            job.FinishedAt = now;
            job.NextAttemptAt = now;
            job.LeaseExpiresAt = null;
            job.LockedBy = null;
            _db.Notifications.Add(TerminalNotification(job, JobStatuses.Cancelled, null, now));
        }

        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    public async Task<BackgroundJob?> RetryAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var job = await _db.BackgroundJobs.FirstOrDefaultAsync(
            row => row.Id == id && row.CreatedByUserId == userId,
            cancellationToken);

        if (job is null || job.Status is not (JobStatuses.Failed or JobStatuses.Cancelled))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        job.Status = JobStatuses.Queued;
        job.Attempt = 0;
        job.QueuedAt = now;
        job.NextAttemptAt = now;
        job.StartedAt = null;
        job.FinishedAt = null;
        job.LockedBy = null;
        job.LeaseExpiresAt = null;
        job.LastHeartbeatAt = null;
        job.ErrorCode = null;
        job.ErrorMessage = null;
        job.ProgressPercent = 0;
        job.ProgressMessage = null;
        job.CancelRequested = false;

        await _db.SaveChangesAsync(cancellationToken);
        return job;
    }

    public async Task<BackgroundJob?> ClaimNextAsync(
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (!_db.Database.IsNpgsql())
        {
            return await ClaimWithEfAsync(workerId, now, cancellationToken);
        }

        var connection = (NpgsqlConnection)_db.Database.GetDbConnection();
        var wasClosed = connection.State != ConnectionState.Open;
        if (wasClosed) await connection.OpenAsync(cancellationToken);

        Guid? claimedId;
        try
        {
            await using var command = new NpgsqlCommand(
                """
                UPDATE background_jobs
                SET status = 'Running',
                    attempt = attempt + 1,
                    started_at = COALESCE(started_at, @now),
                    locked_by = @worker,
                    lease_expires_at = @lease,
                    last_heartbeat_at = @now,
                    next_attempt_at = @now,
                    progress_percent = 0,
                    progress_message = NULL,
                    error_code = NULL,
                    error_message = NULL,
                    updated_at = @now
                WHERE id = (
                    SELECT id FROM background_jobs
                    WHERE status IN ('Queued', 'Retrying')
                      AND next_attempt_at <= @now
                      AND attempt < max_attempts
                    ORDER BY next_attempt_at
                    LIMIT 1
                    FOR UPDATE SKIP LOCKED
                )
                RETURNING id
                """,
                connection);
            command.Parameters.AddWithValue("worker", workerId);
            command.Parameters.AddWithValue("now", now);
            command.Parameters.AddWithValue("lease", now.AddSeconds(_options.LeaseSeconds));
            // An empty queue matches no row, so RETURNING yields no value and the scalar is null.
            claimedId = await command.ExecuteScalarAsync(cancellationToken) as Guid?;
        }
        finally
        {
            if (wasClosed) await connection.CloseAsync();
        }

        if (claimedId is not { } id) return null;

        return await _db.BackgroundJobs
            .AsNoTracking()
            .FirstOrDefaultAsync(job => job.Id == id, cancellationToken);
    }

    private async Task<BackgroundJob?> ClaimWithEfAsync(
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var job = await _db.BackgroundJobs
            .Where(row => (row.Status == JobStatuses.Queued || row.Status == JobStatuses.Retrying)
                && row.NextAttemptAt <= now
                && row.Attempt < row.MaxAttempts)
            .OrderBy(row => row.NextAttemptAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (job is null) return null;

        job.Status = JobStatuses.Running;
        job.Attempt += 1;
        job.StartedAt ??= now;
        job.LockedBy = workerId;
        job.LeaseExpiresAt = now.AddSeconds(_options.LeaseSeconds);
        job.LastHeartbeatAt = now;
        job.NextAttemptAt = now;
        job.ProgressPercent = 0;
        job.ProgressMessage = null;
        job.ErrorCode = null;
        job.ErrorMessage = null;
        await _db.SaveChangesAsync(cancellationToken);

        _db.ChangeTracker.Clear();
        return job;
    }

    public async Task<bool> HeartbeatAsync(
        Guid id,
        string workerId,
        DateTimeOffset now,
        TimeSpan lease,
        int? progressPercent,
        string? progressMessage,
        CancellationToken cancellationToken)
    {
        if (!_db.Database.IsNpgsql())
        {
            var tracked = await _db.BackgroundJobs.FirstOrDefaultAsync(
                job => job.Id == id
                    && job.LockedBy == workerId
                    && job.Status == JobStatuses.Running,
                cancellationToken);
            if (tracked is null) return false;

            tracked.LastHeartbeatAt = now;
            tracked.LeaseExpiresAt = now.Add(lease);
            if (progressPercent is { } percent) tracked.ProgressPercent = percent;
            if (progressMessage is not null) tracked.ProgressMessage = progressMessage;
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }

        var updated = await _db.BackgroundJobs
            .Where(job => job.Id == id
                && job.LockedBy == workerId
                && job.Status == JobStatuses.Running)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.LastHeartbeatAt, now)
                    .SetProperty(job => job.LeaseExpiresAt, now.Add(lease))
                    .SetProperty(
                        job => job.ProgressPercent,
                        job => progressPercent ?? job.ProgressPercent)
                    .SetProperty(
                        job => job.ProgressMessage,
                        job => progressMessage ?? job.ProgressMessage)
                    .SetProperty(job => job.UpdatedAt, now),
                cancellationToken);

        return updated > 0;
    }

    public Task<bool> IsCancelRequestedAsync(Guid id, CancellationToken cancellationToken) =>
        _db.BackgroundJobs
            .AsNoTracking()
            .Where(job => job.Id == id)
            .Select(job => job.CancelRequested)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<Notification>> CompleteAsync(
        Guid id,
        string workerId,
        string status,
        string? resultJson,
        string? errorCode,
        string? errorMessage,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        JobState.EnsureTransition(JobStatuses.Running, status);

        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);
        var job = await _db.BackgroundJobs.FirstOrDefaultAsync(
            row => row.Id == id && row.LockedBy == workerId && row.Status == JobStatuses.Running,
            cancellationToken);

        if (job is null)
        {
            await transaction.RollbackAsync(cancellationToken);
            return [];
        }

        job.Status = status;
        job.FinishedAt = now;
        job.LockedBy = null;
        job.LeaseExpiresAt = null;
        job.NextAttemptAt = now;
        job.Result = resultJson;
        job.ErrorCode = errorCode;
        job.ErrorMessage = Truncate(errorMessage, 500);
        if (status == JobStatuses.Succeeded) job.ProgressPercent = 100;

        var notification = TerminalNotification(job, status, errorCode, now);
        _db.Notifications.Add(notification);
        await _db.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return [notification];
    }

    public async Task<bool> ScheduleRetryAsync(
        Guid id,
        string workerId,
        DateTimeOffset nextAttemptAt,
        string? errorCode,
        string? errorMessage,
        CancellationToken cancellationToken)
    {
        if (!_db.Database.IsNpgsql())
        {
            var tracked = await _db.BackgroundJobs.FirstOrDefaultAsync(
                job => job.Id == id
                    && job.LockedBy == workerId
                    && job.Status == JobStatuses.Running,
                cancellationToken);
            if (tracked is null) return false;

            tracked.Status = JobStatuses.Retrying;
            tracked.NextAttemptAt = nextAttemptAt;
            tracked.LockedBy = null;
            tracked.LeaseExpiresAt = null;
            tracked.ErrorCode = errorCode;
            tracked.ErrorMessage = Truncate(errorMessage, 500);
            await _db.SaveChangesAsync(cancellationToken);
            return true;
        }

        var updated = await _db.BackgroundJobs
            .Where(job => job.Id == id
                && job.LockedBy == workerId
                && job.Status == JobStatuses.Running)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(job => job.Status, JobStatuses.Retrying)
                    .SetProperty(job => job.NextAttemptAt, nextAttemptAt)
                    .SetProperty(job => job.LockedBy, (string?)null)
                    .SetProperty(job => job.LeaseExpiresAt, (DateTimeOffset?)null)
                    .SetProperty(job => job.ErrorCode, errorCode)
                    .SetProperty(job => job.ErrorMessage, Truncate(errorMessage, 500))
                    .SetProperty(job => job.UpdatedAt, DateTimeOffset.UtcNow),
                cancellationToken);

        return updated > 0;
    }

    public async Task ReleaseAsync(
        Guid id,
        string workerId,
        string errorCode,
        string errorMessage,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var job = await _db.BackgroundJobs.FirstOrDefaultAsync(
            row => row.Id == id && row.LockedBy == workerId && row.Status == JobStatuses.Running,
            cancellationToken);

        if (job is null) return;

        job.Status = JobStatuses.Interrupted;
        job.LockedBy = null;
        job.LeaseExpiresAt = null;
        job.ErrorCode = errorCode;
        job.ErrorMessage = Truncate(errorMessage, 500);
        job.NextAttemptAt = now;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task ReleaseGracefullyAsync(
        Guid id,
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var job = await _db.BackgroundJobs.FirstOrDefaultAsync(
            row => row.Id == id && row.LockedBy == workerId && row.Status == JobStatuses.Running,
            cancellationToken);

        if (job is null) return;

        job.Status = JobStatuses.Retrying;
        job.LockedBy = null;
        job.LeaseExpiresAt = null;
        job.ErrorCode = JobErrorCodes.Interrupted;
        job.ErrorMessage = "The server shut down before this job finished.";
        job.NextAttemptAt = now;
        job.ProgressMessage = null;
        await _db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TimeSpan?> GetOldestQueuedAgeAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var oldest = await _db.BackgroundJobs
            .AsNoTracking()
            .Where(job => job.Status == JobStatuses.Queued || job.Status == JobStatuses.Retrying)
            .OrderBy(job => job.NextAttemptAt)
            .Select(job => job.NextAttemptAt)
            .FirstOrDefaultAsync(cancellationToken);

        if (oldest == default) return null;

        return now - oldest;
    }

    public async Task<DateTimeOffset?> GetLastWorkerHeartbeatAsync(
        CancellationToken cancellationToken)
    {
        return await _db.BackgroundJobs
            .AsNoTracking()
            .Where(job => job.LastHeartbeatAt != null)
            .OrderByDescending(job => job.LastHeartbeatAt)
            .Select(job => job.LastHeartbeatAt)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task ReleaseRunningJobsForWorkerAsync(
        string workerIdPrefix,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var jobs = await _db.BackgroundJobs
            .Where(job => job.LockedBy != null
                && job.LockedBy.StartsWith(workerIdPrefix)
                && job.Status == JobStatuses.Running)
            .ToListAsync(cancellationToken);

        foreach (var job in jobs)
        {
            job.Status = JobStatuses.Retrying;
            job.LockedBy = null;
            job.LeaseExpiresAt = null;
            job.ErrorCode = JobErrorCodes.Interrupted;
            job.ErrorMessage = "The server shut down before this job finished.";
            job.NextAttemptAt = now;
            job.ProgressMessage = null;
        }

        if (jobs.Count > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task<int> RecoverAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var candidates = await _db.BackgroundJobs
            .Where(job => job.Status == JobStatuses.Interrupted
                || (job.Status == JobStatuses.Running
                    && job.LeaseExpiresAt != null
                    && job.LeaseExpiresAt < now))
            .OrderBy(job => job.NextAttemptAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        var recovered = 0;
        foreach (var job in candidates)
        {
            var exhausted = job.Attempt >= job.MaxAttempts;
            job.Status = exhausted ? JobStatuses.Failed : JobStatuses.Retrying;
            job.LockedBy = null;
            job.LeaseExpiresAt = null;
            job.ErrorCode = JobErrorCodes.Interrupted;
            job.ErrorMessage = "The worker stopped before this job finished.";
            job.NextAttemptAt = now;
            job.ProgressMessage = null;
            if (exhausted)
            {
                job.FinishedAt = now;
                _db.Notifications.Add(TerminalNotification(job, JobStatuses.Failed, job.ErrorCode, now));
            }

            recovered += 1;
        }

        if (recovered > 0) await _db.SaveChangesAsync(cancellationToken);
        return recovered;
    }

    public async Task<int> PurgeAsync(
        DateTimeOffset before,
        int batchSize,
        CancellationToken cancellationToken)
    {
        if (!_db.Database.IsNpgsql())
        {
            var stale = await _db.BackgroundJobs
                .Where(job => job.FinishedAt != null
                    && job.FinishedAt < before
                    && (job.Status == JobStatuses.Succeeded
                        || job.Status == JobStatuses.Failed
                        || job.Status == JobStatuses.Cancelled))
                .OrderBy(job => job.FinishedAt)
                .Take(batchSize)
                .ToListAsync(cancellationToken);
            _db.BackgroundJobs.RemoveRange(stale);
            await _db.SaveChangesAsync(cancellationToken);
            return stale.Count;
        }

        return await _db.BackgroundJobs
            .Where(job => job.FinishedAt != null
                && job.FinishedAt < before
                && (job.Status == JobStatuses.Succeeded
                    || job.Status == JobStatuses.Failed
                    || job.Status == JobStatuses.Cancelled))
            .OrderBy(job => job.FinishedAt)
            .Take(batchSize)
            .ExecuteDeleteAsync(cancellationToken);
    }

    public async Task<JobQueueCounts> CountsAsync(CancellationToken cancellationToken)
    {
        var counts = await _db.BackgroundJobs
            .AsNoTracking()
            .GroupBy(job => job.Status)
            .Select(group => new { Status = group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Status, row => row.Count, cancellationToken);

        return new JobQueueCounts(
            counts.GetValueOrDefault(JobStatuses.Queued),
            counts.GetValueOrDefault(JobStatuses.Running),
            counts.GetValueOrDefault(JobStatuses.Retrying),
            counts.GetValueOrDefault(JobStatuses.Failed),
            counts.GetValueOrDefault(JobStatuses.Succeeded));
    }

    private static Notification TerminalNotification(
        BackgroundJob job,
        string status,
        string? errorCode,
        DateTimeOffset now) =>
        new()
        {
            RecipientUserId = job.CreatedByUserId,
            Type = status switch
            {
                JobStatuses.Succeeded => NotificationTypes.JobSucceeded,
                JobStatuses.Cancelled => NotificationTypes.JobCancelled,
                _ => NotificationTypes.JobFailed
            },
            ActorUserId = job.CreatedByUserId,
            ActorName = string.Empty,
            EntityType = "job",
            EntityId = job.Id,
            EntityLabel = job.Type,
            Meta = JsonSerializer.Serialize(
                new Dictionary<string, object?>
                {
                    ["jobId"] = job.Id,
                    ["jobType"] = job.Type,
                    ["status"] = status,
                    ["errorCode"] = errorCode
                },
                NotificationJson.Options),
            CreatedAt = now
        };

    private static string? Truncate(string? value, int length) =>
        value is null || value.Length <= length ? value : value[..length];

    public Task SaveChangesAsync(CancellationToken cancellationToken) =>
        _db.SaveChangesAsync(cancellationToken);
}
