using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using sales_portal.api.Jobs;
using sales_portal.core.Configuration;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;
using sales_portal.infrastructure.Jobs;
using Xunit;

namespace SalesPortal.Tests;

[Collection(ProcessEnvironment.Name)]
public class JobRetentionExportTests
{
    [Fact]
    public async Task Purge_deletes_the_export_file_and_tolerates_a_missing_one()
    {
        using var temp = new TempDirectory();
        var exports = Path.Combine(temp.Path, "exports");
        using var factory = new ExportApiFactory(exports);
        var user = factory.SeedUser(UserRole.Admin);
        var jobId = SeedJob(factory, user, JobStatuses.Succeeded, DateTimeOffset.UtcNow.AddDays(-40));
        var withoutFile = SeedJob(factory, user, JobStatuses.Failed, DateTimeOffset.UtcNow.AddDays(-41));
        Directory.CreateDirectory(exports);
        var path = Path.Combine(exports, $"audit-export-{jobId:N}.csv");
        await File.WriteAllTextAsync(path, "old");
        var service = RetentionService(factory);

        await service.CleanupAsync(CancellationToken.None);
        await service.CleanupAsync(CancellationToken.None);

        Assert.False(File.Exists(path));
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(db.BackgroundJobs.Any(job => job.Id == jobId || job.Id == withoutFile));
    }

    [Fact]
    public async Task Cleanup_sweeps_expired_files_and_keeps_fresh_ones()
    {
        using var temp = new TempDirectory();
        var exports = Path.Combine(temp.Path, "exports");
        using var factory = new ExportApiFactory(exports);
        factory.SeedUser(UserRole.Admin);
        Directory.CreateDirectory(exports);
        var expired = Path.Combine(exports, "audit-export-expired.csv");
        var fresh = Path.Combine(exports, "audit-export-fresh.csv");
        await File.WriteAllTextAsync(expired, "old");
        await File.WriteAllTextAsync(fresh, "new");
        File.SetLastWriteTimeUtc(expired, DateTime.UtcNow.AddHours(-25));

        await RetentionService(factory).CleanupAsync(CancellationToken.None);

        Assert.False(File.Exists(expired));
        Assert.True(File.Exists(fresh));
    }

    private static JobRetentionService RetentionService(ExportApiFactory factory) =>
        new(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            factory.Services.GetRequiredService<IOptions<JobOptions>>(),
            factory.Services.GetRequiredService<ExportFileStore>(),
            NullLogger<JobRetentionService>.Instance);

    private static Guid SeedJob(ExportApiFactory factory, Guid userId, string status, DateTimeOffset finishedAt)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var job = new BackgroundJob
        {
            Type = JobTypes.AuditExport,
            Status = status,
            CreatedByUserId = userId,
            FinishedAt = finishedAt
        };
        db.BackgroundJobs.Add(job);
        db.SaveChanges();
        return job.Id;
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
