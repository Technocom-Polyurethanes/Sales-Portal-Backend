using sales_portal.core.IService;

namespace sales_portal.api.Chat;

/// <summary>
/// Ticks the purge job queue. The work itself lives in <see cref="IChatStorageService"/> so it is
/// testable; a crash leaves the job "running" and the next tick resumes it from the criteria.
/// </summary>
public sealed class ChatPurgeWorker : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ChatPurgeWorker> _logger;

    public ChatPurgeWorker(IServiceScopeFactory scopes, ILogger<ChatPurgeWorker> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, stoppingToken);
            using var timer = new PeriodicTimer(Interval);
            do
            {
                await ProcessSafelyAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task ProcessSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var storage = scope.ServiceProvider.GetRequiredService<IChatStorageService>();
            await storage.RunPendingJobAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Chat purge worker failed; retrying on the next tick.");
        }
    }
}
