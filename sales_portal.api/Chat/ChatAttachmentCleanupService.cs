using sales_portal.core.IService;

namespace sales_portal.api.Chat;

/// <summary>
/// Deletes pending uploads (and their files) after an hour: an upload that was never sent as a
/// message would otherwise keep its bytes forever. Registered with the other background jobs.
/// </summary>
public sealed class ChatAttachmentCleanupService : BackgroundService
{
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan PendingLifetime = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<ChatAttachmentCleanupService> _logger;

    public ChatAttachmentCleanupService(
        IServiceScopeFactory scopes, ILogger<ChatAttachmentCleanupService> logger)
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
                await CleanupSafelyAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    private async Task CleanupSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var attachments = scope.ServiceProvider.GetRequiredService<IChatAttachmentService>();
            var deleted = await attachments.CleanupPendingAsync(
                DateTimeOffset.UtcNow - PendingLifetime, cancellationToken);
            if (deleted > 0)
            {
                _logger.LogInformation("Deleted {Count} abandoned chat uploads.", deleted);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Chat upload cleanup failed; retrying on the next tick.");
        }
    }
}
