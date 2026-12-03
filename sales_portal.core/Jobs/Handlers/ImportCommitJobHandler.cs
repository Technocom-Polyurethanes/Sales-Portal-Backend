using System.Text.Json;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.IService;
using sales_portal.core.Jobs;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;

namespace sales_portal.core.Jobs.Handlers;

/// <summary>
/// Runs one import commit. The commit is a single transaction that starts from zero every time,
/// so a crash mid-way rolls back and the retry is safe.
/// </summary>
public sealed class ImportCommitJobHandler(IImportService imports) : IJobHandler
{
    public string Type => JobTypes.ImportCommit;

    public async Task<object?> ExecuteAsync(
        BackgroundJob job,
        IJobProgress progress,
        CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Deserialize<ImportCommitJobPayload>(job.Payload)
            ?? throw new ValidationException("The job payload is not valid.");

        if (payload.ImportId == Guid.Empty)
        {
            throw new ValidationException("The job payload has no import id.");
        }

        await progress.ReportAsync(5, "Starting the import.", cancellationToken);
        var result = await imports.CommitCoreAsync(payload.ImportId, cancellationToken);
        await progress.ReportAsync(95, "Finishing the import.", cancellationToken);
        return result;
    }
}
