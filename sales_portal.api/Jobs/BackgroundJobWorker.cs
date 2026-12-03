using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;
using sales_portal.api.Notifications;
using sales_portal.core.Configuration;
using sales_portal.core.Exceptions;
using sales_portal.core.Jobs;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;

namespace sales_portal.api.Jobs;

/// <summary>
/// Polls Postgres for one job at a time, runs it with a lease and heartbeat, then records a
/// terminal state and its notification in one transaction. All state lives in the database, so a
/// restart loses nothing that was committed.
/// </summary>
public sealed class BackgroundJobWorker : BackgroundService
{
    private static readonly TimeSpan MinRetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MaxRetryDelay = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopes;
    private readonly JobOptions _options;
    private readonly NotificationAnnouncer _announcer;
    private readonly ILogger<BackgroundJobWorker> _logger;
    private readonly string _workerId;
    private int _index;

    public BackgroundJobWorker(
        IServiceScopeFactory scopes,
        IOptions<JobOptions> options,
        NotificationAnnouncer announcer,
        ILogger<BackgroundJobWorker> logger)
    {
        _scopes = scopes;
        _options = options.Value;
        _announcer = announcer;
        _logger = logger;
        _workerId = Truncate($"{Environment.MachineName}:{Environment.ProcessId}", 100);
    }

    protected override Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // One recovery pass at startup catches jobs a previous instance was running.
        _ = RecoverLoopAsync(stoppingToken);

        var workers = Enumerable
            .Range(0, Math.Max(1, _options.MaxConcurrent))
            .Select(_ => Task.Run(() => RunWorkerAsync(Interlocked.Increment(ref _index), stoppingToken), stoppingToken))
            .ToArray();

        return Task.WhenAll(workers);
    }

    private async Task RunWorkerAsync(int number, CancellationToken stoppingToken)
    {
        var workerId = Truncate($"{_workerId}:{number}", 100);
        var idle = TimeSpan.FromSeconds(Math.Max(1, _options.IdlePollSeconds));
        var maxIdle = TimeSpan.FromSeconds(Math.Max(_options.IdlePollSeconds, _options.MaxIdlePollSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job = await WithStoreAsync(store => store.ClaimNextAsync(
                    workerId,
                    DateTimeOffset.UtcNow,
                    stoppingToken));

                if (job is null)
                {
                    await Task.Delay(Jitter(idle), stoppingToken);
                    idle = TimeSpan.FromSeconds(Math.Min(idle.TotalSeconds * 2, maxIdle.TotalSeconds));
                    continue;
                }

                idle = TimeSpan.FromSeconds(Math.Max(1, _options.IdlePollSeconds));
                await RunJobAsync(job, workerId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogError(exception, "The job worker loop failed; retrying.");
                await Task.Delay(Jitter(idle), stoppingToken);
            }
        }
    }

    private async Task RunJobAsync(
        BackgroundJob job,
        string workerId,
        CancellationToken stoppingToken)
    {
        using var executionScope = _scopes.CreateScope();
        var handler = executionScope.ServiceProvider
            .GetRequiredService<JobHandlerRegistry>()
            .Resolve(job.Type);

        if (handler is null)
        {
            await CompleteAsync(job, workerId, JobStatuses.Failed, JobErrorCodes.HandlerFailed,
                $"No handler is registered for job type {job.Type}.");
            return;
        }

        using var cancelSource = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var monitorStop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var monitor = MonitorAsync(job.Id, workerId, cancelSource, monitorStop.Token);

        try
        {
            var progress = new StoreJobProgress(_scopes, job.Id, workerId, _options);
            await handler.ExecuteAsync(job, progress, cancelSource.Token);
            await StopMonitorAsync(monitorStop, monitor);

            var cancelled = await WithStoreAsync(store =>
                store.IsCancelRequestedAsync(job.Id, CancellationToken.None));
            if (cancelled)
            {
                await CompleteAsync(job, workerId, JobStatuses.Cancelled, JobErrorCodes.Cancelled,
                    "The job was cancelled.");
                return;
            }

            await CompleteAsync(job, workerId, JobStatuses.Succeeded, null, null);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            await StopMonitorAsync(monitorStop, monitor);
            await WithStoreAsync(store => store.ReleaseAsync(
                job.Id,
                workerId,
                JobErrorCodes.Interrupted,
                "The server stopped before this job finished.",
                DateTimeOffset.UtcNow,
                CancellationToken.None));
        }
        catch (OperationCanceledException)
        {
            await StopMonitorAsync(monitorStop, monitor);
            await CompleteAsync(job, workerId, JobStatuses.Cancelled, JobErrorCodes.Cancelled,
                "The job was cancelled.");
        }
        catch (Exception exception)
        {
            await StopMonitorAsync(monitorStop, monitor);
            await FailOrRetryAsync(job, workerId, exception);
        }
    }

    private async Task FailOrRetryAsync(
        BackgroundJob job,
        string workerId,
        Exception exception)
    {
        var code = Classify(exception);
        var retryable = JobErrorCodes.IsRetryable(code) && job.Attempt < job.MaxAttempts;

        if (!retryable)
        {
            await CompleteAsync(job, workerId, JobStatuses.Failed, code, exception.Message);
            return;
        }

        var delay = Jitter(TimeSpan.FromSeconds(Math.Min(
            MaxRetryDelay.TotalSeconds,
            MinRetryDelay.TotalSeconds * Math.Pow(2, Math.Max(0, job.Attempt - 1)))));
        await WithStoreAsync(store => store.ScheduleRetryAsync(
            job.Id,
            workerId,
            DateTimeOffset.UtcNow.Add(delay),
            code,
            exception.Message,
            CancellationToken.None));
    }

    private async Task CompleteAsync(
        BackgroundJob job,
        string workerId,
        string status,
        string? errorCode,
        string? errorMessage)
    {
        try
        {
            var rows = await WithStoreAsync(store => store.CompleteAsync(
                job.Id,
                workerId,
                status,
                status == JobStatuses.Succeeded ? ResultJson(job) : null,
                errorCode,
                errorMessage,
                DateTimeOffset.UtcNow,
                CancellationToken.None));

            await _announcer.AnnounceStoredAsync(rows, CancellationToken.None);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not store the terminal state of job {JobId}.", job.Id);
        }
    }

    private static string? ResultJson(BackgroundJob job) =>
        JsonSerializer.Serialize(new
        {
            jobId = job.Id,
            jobType = job.Type,
            payload = TryParse(job.Payload)
        });

    private static JsonElement? TryParse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task MonitorAsync(
        Guid jobId,
        string workerId,
        CancellationTokenSource cancelSource,
        CancellationToken stoppingToken)
    {
        var heartbeat = TimeSpan.FromSeconds(Math.Max(2, _options.HeartbeatSeconds));
        var interval = TimeSpan.FromSeconds(Math.Min(2, heartbeat.TotalSeconds));

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(interval, stoppingToken);

                var requested = await WithStoreAsync(store =>
                    store.IsCancelRequestedAsync(jobId, stoppingToken));
                if (requested)
                {
                    cancelSource.Cancel();
                    return;
                }

                var stillMine = await WithStoreAsync(store => store.HeartbeatAsync(
                    jobId,
                    workerId,
                    DateTimeOffset.UtcNow,
                    TimeSpan.FromSeconds(_options.LeaseSeconds),
                    null,
                    null,
                    stoppingToken));

                if (!stillMine)
                {
                    // The lease was recovered by another instance; stop touching the job.
                    cancelSource.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal: the job finished or the server is stopping.
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The job heartbeat failed for {JobId}.", jobId);
        }
    }

    private static async Task StopMonitorAsync(
        CancellationTokenSource monitorStop,
        Task monitor)
    {
        monitorStop.Cancel();
        try
        {
            await monitor;
        }
        catch (OperationCanceledException)
        {
            // Expected.
        }
    }

    private async Task RecoverLoopAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromSeconds(Math.Max(5, _options.RecoveryIntervalSeconds));
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await WithStoreAsync(store => store.RecoverAsync(DateTimeOffset.UtcNow, stoppingToken));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Job recovery failed; retrying on the next tick.");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<T> WithStoreAsync<T>(Func<IJobStore, Task<T>> action)
    {
        using var scope = _scopes.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<IJobStore>());
    }

    private async Task WithStoreAsync(Func<IJobStore, Task> action)
    {
        using var scope = _scopes.CreateScope();
        await action(scope.ServiceProvider.GetRequiredService<IJobStore>());
    }

    private static string Classify(Exception exception) => exception switch
    {
        ValidationException => JobErrorCodes.Validation,
        NotFoundException => JobErrorCodes.NotFound,
        ConflictException => JobErrorCodes.ImportConflict,
        NpgsqlException { IsTransient: true } => JobErrorCodes.TransientDatabase,
        _ when exception.InnerException is NpgsqlException { IsTransient: true } =>
            JobErrorCodes.TransientDatabase,
        _ => JobErrorCodes.HandlerFailed
    };

    private static TimeSpan Jitter(TimeSpan delay) =>
        TimeSpan.FromMilliseconds(delay.TotalMilliseconds * (0.8 + Random.Shared.NextDouble() * 0.4));

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];

    private sealed class StoreJobProgress(
        IServiceScopeFactory scopes,
        Guid jobId,
        string workerId,
        JobOptions options) : IJobProgress
    {
        public async Task ReportAsync(
            int percent,
            string? message,
            CancellationToken cancellationToken = default)
        {
            using var scope = scopes.CreateScope();
            var store = scope.ServiceProvider.GetRequiredService<IJobStore>();
            await store.HeartbeatAsync(
                jobId,
                workerId,
                DateTimeOffset.UtcNow,
                TimeSpan.FromSeconds(options.LeaseSeconds),
                Math.Clamp(percent, 0, 99),
                message,
                cancellationToken);
        }
    }
}
