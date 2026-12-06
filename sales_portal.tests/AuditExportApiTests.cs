using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;
using Xunit;

namespace SalesPortal.Tests;

[Collection(ProcessEnvironment.Name)]
public class AuditExportApiTests
{
    [Fact]
    public async Task Download_reads_the_file_derived_from_the_job_id_not_the_stored_path()
    {
        using var temp = new TempDirectory();
        var exports = Path.Combine(temp.Path, "exports");
        using var factory = new ExportApiFactory(exports);
        var user = factory.SeedUser(UserRole.Admin);
        using var client = factory.CreateAuthenticatedClient(user);
        var jobId = Guid.NewGuid();
        var hostile = Path.Combine(temp.Path, "hostile.csv");
        await File.WriteAllTextAsync(hostile, "hostile");
        SeedJob(factory, jobId, user, JobStatuses.Succeeded, LegacyResult(hostile));
        var expected = Path.Combine(exports, $"audit-export-{jobId:N}.csv");
        Directory.CreateDirectory(exports);
        await File.WriteAllTextAsync(expected, "derived");

        var response = await client.GetAsync($"/api/audit-logs/export/{jobId}/download");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("derived", await response.Content.ReadAsStringAsync());
        Assert.Equal("hostile", await File.ReadAllTextAsync(hostile));
    }

    [Fact]
    public async Task Download_after_expiry_returns_410_with_a_clear_message()
    {
        using var temp = new TempDirectory();
        using var factory = new ExportApiFactory(Path.Combine(temp.Path, "exports"));
        var user = factory.SeedUser(UserRole.Admin);
        using var client = factory.CreateAuthenticatedClient(user);
        var jobId = Guid.NewGuid();
        SeedJob(factory, jobId, user, JobStatuses.Succeeded, """{"fileName":"old.csv","rowCount":1}""");

        var response = await client.GetAsync($"/api/audit-logs/export/{jobId}/download");

        Assert.Equal(HttpStatusCode.Gone, response.StatusCode);
        Assert.Contains("This export has expired. Run it again.", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Another_users_export_is_not_downloadable()
    {
        using var temp = new TempDirectory();
        var exports = Path.Combine(temp.Path, "exports");
        using var factory = new ExportApiFactory(exports);
        var owner = factory.SeedUser(UserRole.Admin);
        var other = factory.SeedUser(UserRole.Admin);
        using var client = factory.CreateAuthenticatedClient(other);
        var jobId = Guid.NewGuid();
        SeedJob(factory, jobId, owner, JobStatuses.Succeeded, """{"rowCount":1}""");
        Directory.CreateDirectory(exports);
        await File.WriteAllTextAsync(Path.Combine(exports, $"audit-export-{jobId:N}.csv"), "secret");

        var response = await client.GetAsync($"/api/audit-logs/export/{jobId}/download");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task A_job_that_is_not_an_audit_export_is_not_downloadable()
    {
        using var temp = new TempDirectory();
        var exports = Path.Combine(temp.Path, "exports");
        using var factory = new ExportApiFactory(exports);
        var user = factory.SeedUser(UserRole.Admin);
        using var client = factory.CreateAuthenticatedClient(user);
        var jobId = Guid.NewGuid();
        SeedJob(factory, jobId, user, JobStatuses.Succeeded, """{"rowCount":1}""", JobTypes.ImportCommit);
        Directory.CreateDirectory(exports);
        await File.WriteAllTextAsync(Path.Combine(exports, $"audit-export-{jobId:N}.csv"), "not this job");

        var response = await client.GetAsync($"/api/audit-logs/export/{jobId}/download");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData(JobStatuses.Queued)]
    [InlineData(JobStatuses.Failed)]
    public async Task A_queued_or_failed_export_has_no_download(string status)
    {
        using var temp = new TempDirectory();
        using var factory = new ExportApiFactory(Path.Combine(temp.Path, "exports"));
        var user = factory.SeedUser(UserRole.Admin);
        using var client = factory.CreateAuthenticatedClient(user);
        var jobId = Guid.NewGuid();
        SeedJob(factory, jobId, user, status, """{"rowCount":1}""");

        var response = await client.GetAsync($"/api/audit-logs/export/{jobId}/download");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Job_endpoints_hide_a_legacy_stored_file_path()
    {
        using var temp = new TempDirectory();
        using var factory = new ExportApiFactory(Path.Combine(temp.Path, "exports"));
        var user = factory.SeedUser(UserRole.Admin);
        using var client = factory.CreateAuthenticatedClient(user);
        var jobId = Guid.NewGuid();
        var storedPath = Path.Combine(temp.Path, "audit-export-old.csv");
        SeedJob(factory, jobId, user, JobStatuses.Succeeded, LegacyResult(storedPath));

        var mine = await client.GetStringAsync($"/api/jobs/{jobId}");
        var admin = await client.GetStringAsync("/api/system/jobs");

        using var mineBody = JsonDocument.Parse(mine);
        var mineResult = mineBody.RootElement.GetProperty("result");
        Assert.False(mineResult.TryGetProperty("filePath", out _));
        Assert.Equal(1, mineResult.GetProperty("rowCount").GetInt32());
        Assert.DoesNotContain("audit-export-old.csv", mine);

        using var adminBody = JsonDocument.Parse(admin);
        var adminJob = adminBody.RootElement.EnumerateArray()
            .First(item => item.GetProperty("id").GetGuid() == jobId);
        var adminResult = adminJob.GetProperty("result");
        Assert.False(adminResult.TryGetProperty("filePath", out _));
        Assert.Equal(1, adminResult.GetProperty("rowCount").GetInt32());
        Assert.DoesNotContain("audit-export-old.csv", admin);
    }

    private static string LegacyResult(string filePath) =>
        JsonSerializer.Serialize(new { filePath, fileName = "audit-log-old.csv", rowCount = 1 });

    private static void SeedJob(
        ExportApiFactory factory,
        Guid id,
        Guid userId,
        string status,
        string? result = null,
        string type = JobTypes.AuditExport)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.BackgroundJobs.Add(new BackgroundJob
        {
            Id = id,
            Type = type,
            Status = status,
            CreatedByUserId = userId,
            Result = result,
            FinishedAt = status == JobStatuses.Succeeded ? DateTimeOffset.UtcNow : null
        });
        db.SaveChanges();
    }

    private sealed class ExportApiFactory(string exportDirectory) : SalesPortalApiFactory
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting("Jobs:ExportDirectory", exportDirectory);
        }
    }
}
