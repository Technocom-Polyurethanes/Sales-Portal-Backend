using sales_portal.core.DTOs;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;

namespace sales_portal.core.Jobs;

/// <summary>Maps a stored job to the safe shape the API and the browser see.</summary>
public static class JobMapper
{
    public static JobDto ToDto(BackgroundJob job) => new()
    {
        Id = job.Id,
        Type = job.Type,
        Status = job.Status,
        ProgressPercent = job.ProgressPercent,
        ProgressMessage = job.ProgressMessage,
        ErrorCode = job.ErrorCode,
        ErrorMessage = job.ErrorMessage,
        Attempt = job.Attempt,
        MaxAttempts = job.MaxAttempts,
        Resumable = job.Resumable,
        CancelRequested = job.CancelRequested,
        CanCancel = !JobStatuses.IsTerminal(job.Status),
        CanRetry = job.Status is JobStatuses.Failed or JobStatuses.Cancelled,
        Result = JobResult(job.Result),
        CreatedAt = job.CreatedAt,
        QueuedAt = job.QueuedAt,
        StartedAt = job.StartedAt,
        FinishedAt = job.FinishedAt,
        NextAttemptAt = job.NextAttemptAt
    };

    private static System.Text.Json.JsonElement? JobResult(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
