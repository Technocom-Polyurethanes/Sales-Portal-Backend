using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using sales_portal.core.Configuration;
using sales_portal.core.Jobs;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Jobs;
using sales_portal.infrastructure.Jobs.Handlers;
using Xunit;

namespace SalesPortal.Tests;

public class AuditExportJobHandlerTests
{
    [Fact]
    public async Task Export_writes_one_csv_and_returns_no_file_path()
    {
        using var temp = new TempDirectory();
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        db.Context.AuditLogs.Add(Log());
        await db.Context.SaveChangesAsync();
        var files = Store(temp.Path);
        var handler = Handler(db, files);
        var job = Job(basics.User.Id);

        var result = await handler.ExecuteAsync(job, new NoProgress(), CancellationToken.None);
        var json = JsonSerializer.SerializeToElement(result);

        Assert.False(json.TryGetProperty("filePath", out _));
        Assert.DoesNotContain(temp.Path, json.GetRawText());
        Assert.Equal(1, json.GetProperty("rowCount").GetInt32());
        Assert.False(json.GetProperty("truncated").GetBoolean());
        Assert.True(File.Exists(files.PathFor(job.Id)));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
    }

    [Fact]
    public async Task Cancelled_export_leaves_no_csv_and_no_tmp()
    {
        using var temp = new TempDirectory();
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        for (var index = 0; index < 101; index++) db.Context.AuditLogs.Add(Log());
        await db.Context.SaveChangesAsync();
        var files = Store(temp.Path);
        var handler = Handler(db, files);
        var job = Job(basics.User.Id);
        using var cancelled = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            handler.ExecuteAsync(job, new CancelAfterFirstHundred(cancelled), cancelled.Token));

        Assert.False(File.Exists(files.PathFor(job.Id)));
        Assert.Empty(Directory.GetFiles(temp.Path, $"audit-export-{job.Id:N}*"));
    }

    [Fact]
    public async Task A_failed_final_rename_leaves_no_csv_and_no_tmp()
    {
        using var temp = new TempDirectory();
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        db.Context.AuditLogs.Add(Log());
        await db.Context.SaveChangesAsync();
        var files = Store(temp.Path);
        var handler = Handler(db, files);
        var job = Job(basics.User.Id);
        files.EnsureDirectory();
        Directory.CreateDirectory(files.PathFor(job.Id));

        var exception = await Record.ExceptionAsync(() =>
            handler.ExecuteAsync(job, new NoProgress(), CancellationToken.None));

        Assert.NotNull(exception);
        Assert.DoesNotContain(temp.Path, exception!.Message);
        Assert.Empty(Directory.GetFiles(temp.Path, "*.tmp"));
        Assert.Empty(Directory.GetFiles(temp.Path, "*.csv"));
    }

    private static AuditExportJobHandler Handler(TestDatabase db, ExportFileStore files) =>
        new(db.Context, files, NullLogger<AuditExportJobHandler>.Instance);

    private static BackgroundJob Job(Guid userId) => new()
    {
        Type = JobTypes.AuditExport,
        Status = JobStatuses.Running,
        CreatedByUserId = userId,
        Payload = "{}"
    };

    private static AuditLog Log() => new()
    {
        Action = "offer.created",
        Category = "offers",
        Description = "Changed",
        HttpMethod = "POST",
        Path = "/api/offers",
        StatusCode = 201
    };

    private static ExportFileStore Store(string directory) =>
        new(
            Microsoft.Extensions.Options.Options.Create(new JobOptions { ExportDirectory = directory }),
            NullLogger<ExportFileStore>.Instance);

    private sealed class NoProgress : IJobProgress
    {
        public Task ReportAsync(int percent, string? message, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    /// <summary>Cancels once rows have been written, so the handler's cleanup actually runs.</summary>
    private sealed class CancelAfterFirstHundred(CancellationTokenSource source) : IJobProgress
    {
        public Task ReportAsync(int percent, string? message, CancellationToken cancellationToken = default)
        {
            if (percent > 10) source.Cancel();
            return Task.CompletedTask;
        }
    }
}
