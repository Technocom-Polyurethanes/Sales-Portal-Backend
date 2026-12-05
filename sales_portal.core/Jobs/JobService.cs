using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Live;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;

namespace sales_portal.core.Jobs;

public sealed class JobService(
    IJobStore store,
    IChangeBroadcaster? changes = null) : IJobService
{
    private readonly IJobStore _store = store;
    private readonly IChangeBroadcaster _changes = changes ?? NoChangeBroadcaster.Instance;

    public async Task<List<JobDto>> ListMineAsync(
        Guid userId,
        int limit,
        CancellationToken cancellationToken)
    {
        var jobs = await _store.ListMineAsync(userId, Math.Clamp(limit, 1, 100), cancellationToken);
        return jobs.Select(JobMapper.ToDto).ToList();
    }

    public async Task<List<AdminJobDto>> ListAllAsync(
        string? status,
        int limit,
        CancellationToken cancellationToken)
    {
        if (status is not null && !JobStatuses.All.Contains(status))
        {
            throw new ValidationException($"Unknown job status '{status}'.");
        }

        var jobs = await _store.ListAllAsync(status, Math.Clamp(limit, 1, 200), cancellationToken);
        return jobs.Select(JobMapper.ToAdminDto).ToList();
    }

    public async Task<JobDto?> GetMineAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var job = await _store.GetMineAsync(id, userId, cancellationToken);
        return job is null ? null : JobMapper.ToDto(job);
    }

    public async Task<JobDto?> CancelAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var cancelled = await _store.RequestCancelAsync(id, userId, cancellationToken);
        if (!cancelled) return null;

        _changes.Publish([ChangeTopics.Jobs]);
        var job = await _store.GetMineAsync(id, userId, cancellationToken);
        return job is null ? null : JobMapper.ToDto(job);
    }

    public async Task<JobDto?> RetryAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var job = await _store.RetryAsync(id, userId, cancellationToken);
        if (job is null) return null;

        _changes.Publish([ChangeTopics.Jobs]);
        return JobMapper.ToDto(job);
    }

    public Task<JobQueueCounts> CountsAsync(CancellationToken cancellationToken) =>
        _store.CountsAsync(cancellationToken);

    public Task<TimeSpan?> GetOldestQueuedAgeAsync(CancellationToken cancellationToken) =>
        _store.GetOldestQueuedAgeAsync(DateTimeOffset.UtcNow, cancellationToken);

    public Task<DateTimeOffset?> GetLastWorkerHeartbeatAsync(CancellationToken cancellationToken) =>
        _store.GetLastWorkerHeartbeatAsync(cancellationToken);

    public async Task<BackgroundJob?> AdminRetryAsync(Guid id, CancellationToken cancellationToken)
    {
        var job = await _store.GetAsync(id, cancellationToken);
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

        await _store.SaveChangesAsync(cancellationToken);
        _changes.Publish([ChangeTopics.Jobs]);
        return job;
    }
}
