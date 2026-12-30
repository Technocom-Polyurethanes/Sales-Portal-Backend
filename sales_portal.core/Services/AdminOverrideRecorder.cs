using sales_portal.core.Audit;
using sales_portal.core.Notifications;

namespace sales_portal.core.Services;

internal static class AdminOverrideRecorder
{
    public static void RecordAdditional(
        IAuditContext? audit,
        INotificationPublisher? publisher,
        Guid actorUserId,
        string actorName,
        string entityType,
        Guid entityId,
        string entityLabel,
        string @lock,
        string? reason,
        IReadOnlyDictionary<string, string>? extraDetails = null)
    {
        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["lock"] = @lock };
        if (trimmedReason is not null)
        {
            details["reason"] = trimmedReason;
        }
        if (extraDetails is not null)
        {
            foreach (var (key, value) in extraDetails)
            {
                details[key] = value;
            }
        }

        var description = trimmedReason is null
            ? $"Admin overrode workflow lock: {@lock}"
            : $"Admin overrode workflow lock ({@lock}): {trimmedReason}";

        audit?.AddAdditionalAction(AuditActions.OfferAdminOverride, description, details);
        PublishNotification(publisher, actorUserId, actorName, entityType, entityId, entityLabel, @lock, trimmedReason);
    }

    public static void RecordPrimary(
        IAuditContext? audit,
        INotificationPublisher? publisher,
        Guid actorUserId,
        string actorName,
        string entityType,
        Guid entityId,
        string entityLabel,
        string @lock,
        string? reason)
    {
        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        audit?.SetEntity(entityType, entityId, entityLabel);
        audit?.AddDetail("lock", @lock);
        if (trimmedReason is not null)
        {
            audit?.AddDetail("reason", trimmedReason);
        }
        audit?.SetDescription(trimmedReason is null
            ? $"Admin overrode workflow lock: {@lock}"
            : $"Admin overrode workflow lock ({@lock}): {trimmedReason}");

        PublishNotification(publisher, actorUserId, actorName, entityType, entityId, entityLabel, @lock, trimmedReason);
    }

    private static void PublishNotification(
        INotificationPublisher? publisher,
        Guid actorUserId,
        string actorName,
        string entityType,
        Guid entityId,
        string entityLabel,
        string @lock,
        string? trimmedReason)
    {
        if (publisher is null)
        {
            return;
        }

        var meta = new Dictionary<string, object?> { ["lock"] = @lock };
        if (trimmedReason is not null)
        {
            meta["reason"] = trimmedReason;
        }

        publisher.PublishInBackground(new NotificationEvent(
            NotificationTypes.OfferAdminOverride,
            actorUserId,
            actorName,
            entityType,
            entityId,
            entityLabel,
            meta));
    }
}
