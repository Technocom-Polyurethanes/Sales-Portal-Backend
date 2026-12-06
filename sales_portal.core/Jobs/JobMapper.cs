using sales_portal.core.DTOs;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;
using System.Text.Json.Nodes;

namespace sales_portal.core.Jobs;

/// <summary>Maps a stored job to the safe shape the API and the browser see.</summary>
public static class JobMapper
{
    public static JobDto ToDto(BackgroundJob job) => Fill(new JobDto(), job);

    /// <summary>The same safe shape plus the owner. The job's own User must be loaded.</summary>
    public static AdminJobDto ToAdminDto(BackgroundJob job)
    {
        var dto = Fill(new AdminJobDto(), job);
        dto.UserId = job.CreatedByUserId;
        dto.UserName = job.CreatedByUser?.FullName ?? string.Empty;
        return dto;
    }

    private static T Fill<T>(T dto, BackgroundJob job) where T : JobDto
    {
        dto.Id = job.Id;
        dto.Type = job.Type;
        dto.Status = job.Status;
        dto.ProgressPercent = job.ProgressPercent;
        dto.ProgressMessage = job.ProgressMessage;
        dto.ErrorCode = job.ErrorCode;
        dto.ErrorMessage = job.ErrorMessage;
        dto.Attempt = job.Attempt;
        dto.MaxAttempts = job.MaxAttempts;
        dto.Resumable = job.Resumable;
        dto.CancelRequested = job.CancelRequested;
        dto.CanCancel = !JobStatuses.IsTerminal(job.Status);
        dto.CanRetry = job.Status is JobStatuses.Failed or JobStatuses.Cancelled;
        dto.Result = JobResult(job.Result);
        dto.CreatedAt = job.CreatedAt;
        dto.QueuedAt = job.QueuedAt;
        dto.StartedAt = job.StartedAt;
        dto.FinishedAt = job.FinishedAt;
        dto.NextAttemptAt = job.NextAttemptAt;
        return dto;
    }

    private static System.Text.Json.JsonElement? JobResult(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            // Older export rows stored an absolute server path; never hand it to a client.
            var node = JsonNode.Parse(json);
            if (node is JsonObject result)
            {
                result.Remove("filePath");
            }

            return System.Text.Json.JsonSerializer.SerializeToElement(node);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }
}
