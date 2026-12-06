using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using sales_portal.core.Audit;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Jobs;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;

namespace sales_portal.infrastructure.Jobs.Handlers;

/// <summary>
/// Runs an audit export as a background job. The export streams CSV to a temp file in the
/// export folder and renames it into place; the result carries only safe facts.
/// </summary>
public sealed class AuditExportJobHandler(
    AppDbContext db,
    ExportFileStore exportFiles,
    ILogger<AuditExportJobHandler> logger) : IJobHandler
{
    public string Type => JobTypes.AuditExport;

    public async Task<object?> ExecuteAsync(
        BackgroundJob job,
        IJobProgress progress,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<AuditExportJobPayload>(job.Payload)
            ?? throw new ValidationException("The job payload is not valid.");

        await progress.ReportAsync(5, "Preparing the audit export.", cancellationToken);

        var query = db.AuditLogs.AsNoTracking().AsQueryable();

        if (payload.From is not null) query = query.Where(log => log.OccurredAt >= payload.From);
        if (payload.To is not null) query = query.Where(log => log.OccurredAt <= payload.To);
        if (payload.ActorId is not null) query = query.Where(log => log.ActorUserId == payload.ActorId);
        if (!string.IsNullOrWhiteSpace(payload.Category))
            query = query.Where(log => log.Category.ToLower() == payload.Category.ToLower());
        if (!string.IsNullOrWhiteSpace(payload.Action))
            query = query.Where(log => log.Action.ToLower() == payload.Action.ToLower());
        if (!string.IsNullOrWhiteSpace(payload.EntityType))
            query = query.Where(log => log.EntityType != null && log.EntityType.ToLower() == payload.EntityType.ToLower());
        if (!string.IsNullOrWhiteSpace(payload.Outcome))
            query = query.Where(log => log.Outcome.ToLower() == payload.Outcome.ToLower());
        if (!string.IsNullOrWhiteSpace(payload.Search))
        {
            var term = payload.Search.ToLower();
            query = query.Where(log =>
                log.Description.ToLower().Contains(term) ||
                (log.EntityLabel != null && log.EntityLabel.ToLower().Contains(term)) ||
                log.ActorUsername.ToLower().Contains(term));
        }

        query = query.OrderByDescending(log => log.OccurredAt).ThenByDescending(log => log.Id);

        const int ExportCap = 10_000;
        var matched = await query.CountAsync(cancellationToken);
        var rowCount = Math.Min(matched, ExportCap);

        await progress.ReportAsync(10, $"Exporting {rowCount} rows...", cancellationToken);

        // Stream the CSV to a temp file in the export folder, then rename it into place.
        var tempPath = exportFiles.NewTempPath(job.Id);
        int exported = 0;
        try
        {
            exportFiles.EnsureDirectory();

            await using (var fileStream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bom = new byte[] { 0xEF, 0xBB, 0xBF };
                await fileStream.WriteAsync(bom, cancellationToken);
                await using var writer = new StreamWriter(fileStream, new UTF8Encoding(false), 4096, leaveOpen: true);
                await writer.WriteLineAsync(
                    "occurred_at,actor,action,category,outcome,entity,description,path,status_code,duration_ms,user_agent");

                await foreach (var row in query.Take(ExportCap).AsAsyncEnumerable().WithCancellation(cancellationToken))
                {
                    await writer.WriteLineAsync(string.Join(',', new[]
                    {
                        Escape(row.OccurredAt.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
                        Escape(row.ActorUsername),
                        Escape(row.Action),
                        Escape(row.Category),
                        Escape(row.Outcome),
                        Escape(row.EntityLabel ?? row.EntityType),
                        Escape(row.Description),
                        Escape(row.Path),
                        row.StatusCode.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        row.DurationMs?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty,
                        Escape(row.UserAgent)
                    }));

                    exported++;
                    if (exported % 100 == 0)
                    {
                        await progress.ReportAsync(
                            10 + (int)(80 * (double)exported / rowCount),
                            $"Exported {exported} of {rowCount} rows...",
                            cancellationToken);
                    }
                }

                await writer.FlushAsync(cancellationToken);
            }

            await progress.ReportAsync(95, "Finalizing the export.", cancellationToken);
            exportFiles.Commit(job.Id, tempPath);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // The stored error message reaches the job's owner: never put the server path in it.
            logger.LogError(exception, "The audit export file of job {JobId} could not be written.", job.Id);
            throw new IOException("The export file could not be written.", exception);
        }
        finally
        {
            // A failed or cancelled run must not leave a half-written file behind.
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A leftover temp file is swept by the export TTL.
            }
        }

        // Only safe facts: the download derives the path from the job id.
        var result = new
        {
            fileName = ExportFileStore.FileName(job.Id),
            rowCount = exported,
            totalMatched = matched,
            cap = ExportCap,
            truncated = matched > ExportCap
        };

        return result;
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;

        var text = value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' or '\n'
            ? $"'{value}"
            : value;
        return text.Contains(',') || text.Contains('"') || text.Contains('\r') || text.Contains('\n')
            ? $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\""
            : text;
    }
}