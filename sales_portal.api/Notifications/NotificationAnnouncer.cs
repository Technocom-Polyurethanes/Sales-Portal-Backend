using System.Text;
using System.Text.Json;
using Npgsql;
using sales_portal.api.Live;
using sales_portal.core.Notifications;
using sales_portal.domain.Models;

namespace sales_portal.api.Notifications;

/// <summary>
/// Delivers stored notifications to open streams on this instance and to every other instance
/// through pg_notify. Shared by the request-path publisher and the job worker so both deliver
/// exactly the same way.
/// </summary>
public sealed class NotificationAnnouncer
{
    // PostgreSQL caps a NOTIFY payload at 8000 bytes; stay well below it.
    private const int MaxPayloadBytes = 7_000;
    private const int RecipientsPerNotice = 16;
    private const string Channel = "portal_events";

    private readonly INotificationBroadcaster _broadcaster;
    private readonly string? _connectionString;
    private readonly ILogger<NotificationAnnouncer> _logger;

    public NotificationAnnouncer(
        INotificationBroadcaster broadcaster,
        IConfiguration configuration,
        ILogger<NotificationAnnouncer> logger)
    {
        _broadcaster = broadcaster;
        _connectionString = PostgresNotificationListener.ResolveConnectionString(configuration);
        _logger = logger;
    }

    public async Task AnnounceAsync(
        NotificationEventPayload payload,
        CancellationToken cancellationToken)
    {
        // Local delivery never depends on a listener: the broadcaster dedupes by row id, so a
        // healthy listener cannot produce a second toast and a broken one cannot lose this instance.
        _broadcaster.Publish(payload);
        // Notify even when this instance's listener is down: another instance may still be
        // listening, and a failed pg_notify is caught by the caller.
        if (string.IsNullOrWhiteSpace(_connectionString)) return;

        var recipients = payload.Recipients;
        for (var offset = 0; offset < recipients.Count;)
        {
            var count = Math.Min(RecipientsPerNotice, recipients.Count - offset);
            string json;
            while (true)
            {
                var batch = new NotificationEventPayload(
                    payload.Notification,
                    recipients.Skip(offset).Take(count).ToArray());
                json = JsonSerializer.Serialize(batch, NotificationJson.Options);
                if (Encoding.UTF8.GetByteCount(json) <= MaxPayloadBytes || count == 1) break;
                count /= 2;
            }
            offset += count;

            if (Encoding.UTF8.GetByteCount(json) > MaxPayloadBytes)
            {
                _logger.LogWarning(
                    "Notification payload for {Type} exceeds the notify limit.",
                    payload.Notification.Type);
                continue;
            }

            await using var connection = PostgresNotificationListener.CreateConnection(
                _connectionString!,
                "SalesPortalNotifications");
            await connection.OpenAsync(cancellationToken);
            await using var command = new NpgsqlCommand(
                $"SELECT pg_notify('{Channel}', @payload)",
                connection);
            command.Parameters.AddWithValue("payload", json);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    /// <summary>Announces terminal-job notifications stored in the same transaction as the job update.</summary>
    public async Task AnnounceStoredAsync(
        IReadOnlyList<Notification> rows,
        CancellationToken cancellationToken)
    {
        if (rows.Count == 0) return;

        var first = rows[0];
        var dto = new NotificationDto
        {
            Id = first.Id,
            Type = first.Type,
            ActorName = first.ActorName,
            EntityType = first.EntityType,
            EntityId = first.EntityId,
            EntityLabel = first.EntityLabel,
            Meta = DeserializeMeta(first.Meta),
            CreatedAt = first.CreatedAt
        };
        var deliveries = rows
            .Select(row => new NotificationDelivery(row.RecipientUserId, row.Id))
            .ToArray();

        await AnnounceAsync(new NotificationEventPayload(dto, deliveries), cancellationToken);
    }

    private static IReadOnlyDictionary<string, object?> DeserializeMeta(string meta)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, object?>>(
                meta,
                NotificationJson.Options) ?? new Dictionary<string, object?>();
        }
        catch (JsonException)
        {
            return new Dictionary<string, object?>();
        }
    }
}
