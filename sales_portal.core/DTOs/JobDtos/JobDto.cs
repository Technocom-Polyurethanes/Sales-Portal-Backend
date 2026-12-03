using System.Text.Json;

namespace sales_portal.core.DTOs;

/// <summary>
/// Safe job view. Payload, checkpoint, lease owner and stack traces stay server-side.
/// </summary>
public class JobDto
{
    public Guid Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int ProgressPercent { get; set; }
    public string? ProgressMessage { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public int Attempt { get; set; }
    public int MaxAttempts { get; set; }
    public bool Resumable { get; set; }
    public bool CancelRequested { get; set; }
    public bool CanCancel { get; set; }
    public bool CanRetry { get; set; }
    public JsonElement? Result { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset QueuedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
}
