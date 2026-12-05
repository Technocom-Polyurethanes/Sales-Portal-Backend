using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using sales_portal.core.Audit;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Jobs;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;

namespace sales_portal.infrastructure.Jobs.Handlers;

/// <summary>
/// Runs an audit export as a background job. The export streams CSV to a temporary file,
/// then stores the file path in the job result for the user to download.
/// </summary>
public sealed class AuditExportJobHandler(
    AppDbContext db) : IJobHandler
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

        // Stream the CSV to a temporary file
        var tempPath = Path.Combine(Path.GetTempPath(), $"audit-export-{job.Id}.csv");
        int exported = 0;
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

        // Store the file path in the job result
        var result = new
        {
            filePath = tempPath,
            fileName = $"audit-log-{DateTimeOffset.UtcNow:yyyyMMdd-HHmm}.csv",
            rowCount = exported,
            totalMatched = matched,
            cap = ExportCap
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