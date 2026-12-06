using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using sales_portal.core.Configuration;
using sales_portal.core.Jobs;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.infrastructure.Contexts;
using sales_portal.infrastructure.Jobs;

namespace sales_portal.api.Jobs;

/// <summary>
/// Deletes old terminal jobs (and their export files), expires export files on a shorter
/// clock, and clears stale offer idempotency keys. All of it is safe to lose: the keys only
/// need to outlive a client's retry window.
/// </summary>
public sealed class JobRetentionService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private const int BatchSize = 1000;

    private readonly IServiceScopeFactory _scopes;
    private readonly JobOptions _options;
    private readonly ExportFileStore _files;
    private readonly ILogger<JobRetentionService> _logger;

    public JobRetentionService(
        IServiceScopeFactory scopes,
        IOptions<JobOptions> options,
        ExportFileStore files,
        ILogger<JobRetentionService> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _files = files;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Yield();

            // Expired files go first, including the ones the old handler left in the temp folder.
            _files.SweepExpired(DateTimeOffset.UtcNow);
            _files.SweepLegacy(DateTimeOffset.UtcNow);

            await Task.Delay(StartupDelay, stoppingToken);
            await CleanupAsync(stoppingToken);

            using var timer = new PeriodicTimer(Interval);
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await CleanupAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    public async Task CleanupAsync(CancellationToken cancellationToken)
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            var before = now.AddDays(-Math.Max(1, _options.RetentionDays));
            _files.SweepExpired(now);

            using var scope = _scopes.CreateScope();

            var store = scope.ServiceProvider.GetRequiredService<IJobStore>();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var jobs = 0;
            while (true)
            {
                // Read the ids first: a set-based delete does not return the rows it removed.
                // Same predicate and order as the purge, so the files follow the rows.
                var batch = await db.BackgroundJobs
                    .Where(job => job.FinishedAt != null
                        && job.FinishedAt < before
                        && (job.Status == JobStatuses.Succeeded
                            || job.Status == JobStatuses.Failed
                            || job.Status == JobStatuses.Cancelled))
                    .OrderBy(job => job.FinishedAt)
                    .Take(BatchSize)
                    .Select(job => new { job.Id, job.Type })
                    .ToListAsync(cancellationToken);

                var deleted = await store.PurgeAsync(before, BatchSize, cancellationToken);
                foreach (var job in batch.Where(row => row.Type == JobTypes.AuditExport))
                {
                    _files.Delete(job.Id);
                }

                if (deleted == 0) break;
                jobs += deleted;
            }

            var keys = db.Database.IsNpgsql()
                ? await db.Database.ExecuteSqlInterpolatedAsync(
                    $"""
                    UPDATE offers
                    SET idempotency_key = NULL
                    WHERE idempotency_key IS NOT NULL
                      AND created_at < NOW() - make_interval(days => {Math.Max(1, _options.RetentionDays)})
                    """,
                    cancellationToken)
                : 0;

            if (jobs > 0 || keys > 0)
            {
                _logger.LogInformation(
                    "Removed {Jobs} old jobs and cleared {Keys} old offer idempotency keys.",
                    jobs,
                    keys);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Job retention cleanup failed; retrying on the next tick.");
        }
    }
}
