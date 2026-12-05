using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Live;
using sales_portal.domain.Enums;

namespace sales_portal.core.Jobs;

public sealed class JobService(
    IJobStore store,
    IChangeBroadcaster? changes = null) : IJobService
{
    private readonly IChangeBroadcaster _changes = changes ?? NoChangeBroadcaster.Instance;

    public async Task<List<JobDto>> ListMineAsync(
        Guid userId,
        int limit,
        CancellationToken cancellationToken)
    {
        var jobs = await store.ListMineAsync(userId, Math.Clamp(limit, 1, 100), cancellationToken);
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

        var jobs = await store.ListAllAsync(status, Math.Clamp(limit, 1, 200), cancellationToken);
        return jobs.Select(JobMapper.ToAdminDto).ToList();
    }

    public async Task<JobDto?> GetMineAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var job = await store.GetMineAsync(id, userId, cancellationToken);
        return job is null ? null : JobMapper.ToDto(job);
    }

    public async Task<JobDto?> CancelAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var cancelled = await store.RequestCancelAsync(id, userId, cancellationToken);
        if (!cancelled) return null;

        _changes.Publish([ChangeTopics.Jobs]);
        var job = await store.GetMineAsync(id, userId, cancellationToken);
        return job is null ? null : JobMapper.ToDto(job);
    }

    public async Task<JobDto?> RetryAsync(
        Guid id,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var job = await store.RetryAsync(id, userId, cancellationToken);
        if (job is null) return null;

        _changes.Publish([ChangeTopics.Jobs]);
        return JobMapper.ToDto(job);
    }

    public Task<JobQueueCounts> CountsAsync(CancellationToken cancellationToken) =>
        store.CountsAsync(cancellationToken);
}
