using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using sales_portal.core.Configuration;
using sales_portal.core.Jobs;
using sales_portal.infrastructure.Contexts;

namespace sales_portal.api.Jobs;

/// <summary>
/// Deletes old terminal jobs and clears stale offer idempotency keys. Both are safe to lose:
/// the keys only need to outlive a client's retry window.
/// </summary>
public sealed class JobRetentionService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
    private const int BatchSize = 1000;

    private readonly IServiceScopeFactory _scopes;
    private readonly JobOptions _options;
    private readonly ILogger<JobRetentionService> _logger;

    public JobRetentionService(
        IServiceScopeFactory scopes,
        IOptions<JobOptions> options,
        ILogger<JobRetentionService> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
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

    private async Task CleanupAsync(CancellationToken cancellationToken)
    {
        try
        {
            var before = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, _options.RetentionDays));
            using var scope = _scopes.CreateScope();

            var store = scope.ServiceProvider.GetRequiredService<IJobStore>();
            var jobs = 0;
            while (true)
            {
                var deleted = await store.PurgeAsync(before, BatchSize, cancellationToken);
                if (deleted == 0) break;
                jobs += deleted;
            }

            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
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
