namespace sales_portal.domain.Models;

/// <summary>
/// One durable unit of background work. Payload and checkpoint stay small; large input lives in
/// the domain table that created the job (for example import_batches.rows_json).
/// </summary>
public class BackgroundJob : BaseEntity
{
    public string Type { get; set; } = string.Empty;
    public string Status { get; set; } = Enums.JobStatuses.Queued;
    public string Payload { get; set; } = "{}";
    public string? Result { get; set; }
    public int ProgressPercent { get; set; }
    public string? ProgressMessage { get; set; }
    public string? Checkpoint { get; set; }
    public int Attempt { get; set; }
    public int MaxAttempts { get; set; } = 3;
    public string? IdempotencyKey { get; set; }
    public Guid CreatedByUserId { get; set; }
    public User CreatedByUser { get; set; } = default!;
    public DateTimeOffset QueuedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? LockedBy { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset? LastHeartbeatAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; } = DateTimeOffset.UtcNow;
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public bool Resumable { get; set; }
    public bool CancelRequested { get; set; }
}
