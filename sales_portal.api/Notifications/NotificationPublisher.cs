using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using sales_portal.core.Notifications;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;

namespace sales_portal.api.Notifications;

/// <summary>
/// Stores one inbox row per eligible user, then announces it. A broken notification path is logged
/// and swallowed so it can never fail the write that caused it.
/// </summary>
public sealed class NotificationPublisher : INotificationPublisher
{
    private readonly IServiceScopeFactory _scopes;
    private readonly NotificationAnnouncer _announcer;
    private readonly ILogger<NotificationPublisher> _logger;

    public NotificationPublisher(
        IServiceScopeFactory scopes,
        NotificationAnnouncer announcer,
        ILogger<NotificationPublisher> logger)
    {
        _scopes = scopes;
        _announcer = announcer;
        _logger = logger;
    }

    public async Task PublishAsync(
        NotificationEvent notification,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var metaJson = JsonSerializer.Serialize(
                notification.Meta ?? new Dictionary<string, object?>(),
                NotificationJson.Options);

            NotificationEventPayload payload;
            using (var scope = _scopes.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var users = await db.Users.AsNoTracking().ToListAsync(cancellationToken);
                var recipients = NotificationAudience.Recipients(
                    users,
                    notification.Type,
                    notification.ActorUserId,
                    notification.RecipientUserIds);
                if (recipients.Count == 0) return;

                var createdAt = DateTimeOffset.UtcNow;
                var rows = recipients.Select(user => new Notification
                {
                    RecipientUserId = user.Id,
                    Type = notification.Type,
                    ActorUserId = notification.ActorUserId,
                    ActorName = notification.ActorName,
                    EntityType = notification.EntityType,
                    EntityId = notification.EntityId,
                    EntityLabel = notification.EntityLabel,
                    Meta = metaJson,
                    CreatedAt = createdAt
                }).ToList();

                db.Notifications.AddRange(rows);
                await db.SaveChangesAsync(cancellationToken);

                var dto = new NotificationDto
                {
                    Id = rows[0].Id,
                    Type = notification.Type,
                    ActorName = notification.ActorName,
                    EntityType = notification.EntityType,
                    EntityId = notification.EntityId,
                    EntityLabel = notification.EntityLabel,
                    Meta = JsonSerializer.Deserialize<Dictionary<string, object?>>(
                        metaJson,
                        NotificationJson.Options) ?? new Dictionary<string, object?>(),
                    CreatedAt = createdAt
                };
                var deliveries = rows
                    .Select(row => new NotificationDelivery(row.RecipientUserId, row.Id))
                    .ToArray();
                payload = new NotificationEventPayload(dto, deliveries);
            }

            await _announcer.AnnounceAsync(payload, cancellationToken);
        }
        catch (Exception exception)
        {
            _logger.LogError(exception, "Could not publish notification {Type}.", notification.Type);
        }
    }
}
