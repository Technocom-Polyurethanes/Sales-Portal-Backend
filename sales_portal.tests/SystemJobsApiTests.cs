using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;
using Xunit;

namespace SalesPortal.Tests;

[Collection(ProcessEnvironment.Name)]
public class SystemJobsApiTests : IClassFixture<SalesPortalApiFactory>
{
    private readonly SalesPortalApiFactory _factory;

    public SystemJobsApiTests(SalesPortalApiFactory factory)
    {
        _factory = factory;
    }

    [Theory]
    [InlineData("Sales")]
    [InlineData("Accountant")]
    public async Task Non_admins_cannot_list_every_users_jobs(string role)
    {
        using var client = _factory.CreateAuthenticatedClient(role: role);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/system/jobs")).StatusCode);
    }

    [Fact]
    public async Task Admin_sees_another_users_failed_job_with_the_owner_and_can_filter_by_status()
    {
        var ownerId = _factory.SeedUser(UserRole.Sales);
        var failedId = Guid.NewGuid();
        var succeededId = Guid.NewGuid();
        string ownerName;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            ownerName = (await db.Users.SingleAsync(user => user.Id == ownerId)).FullName;
            db.BackgroundJobs.AddRange(
                new BackgroundJob
                {
                    Id = failedId,
                    Type = "test.job",
                    Status = JobStatuses.Failed,
                    CreatedByUserId = ownerId,
                    ErrorCode = "interrupted",
                    ErrorMessage = "The server restarted while the job was running."
                },
                new BackgroundJob
                {
                    Id = succeededId,
                    Type = "test.job",
                    Status = JobStatuses.Succeeded,
                    CreatedByUserId = ownerId
                });
            await db.SaveChangesAsync();
        }

        using var admin = _factory.CreateAuthenticatedClient(role: "Admin");

        var failedOnly = await admin.GetFromJsonAsync<JsonElement>("/api/system/jobs?status=Failed");
        var failed = failedOnly.EnumerateArray().Single(job => job.GetProperty("id").GetGuid() == failedId);
        Assert.Equal("interrupted", failed.GetProperty("errorCode").GetString());
        Assert.Equal(ownerId, failed.GetProperty("userId").GetGuid());
        Assert.Equal(ownerName, failed.GetProperty("userName").GetString());
        Assert.DoesNotContain(
            failedOnly.EnumerateArray(),
            job => job.GetProperty("id").GetGuid() == succeededId);

        var everything = await admin.GetFromJsonAsync<JsonElement>("/api/system/jobs");
        var ids = everything.EnumerateArray().Select(job => job.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(failedId, ids);
        Assert.Contains(succeededId, ids);
    }

    [Fact]
    public async Task The_admin_list_never_exposes_payload_checkpoint_or_lease_details()
    {
        var ownerId = _factory.SeedUser(UserRole.Sales);
        var jobId = Guid.NewGuid();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BackgroundJobs.Add(new BackgroundJob
            {
                Id = jobId,
                Type = "test.job",
                Status = JobStatuses.Running,
                CreatedByUserId = ownerId,
                Payload = "{\"secret\":\"do-not-leak\"}",
                Checkpoint = "{\"row\":7}",
                LockedBy = "worker-secret"
            });
            await db.SaveChangesAsync();
        }

        using var admin = _factory.CreateAuthenticatedClient(role: "Admin");
        var text = await admin.GetStringAsync("/api/system/jobs");

        Assert.Contains(jobId.ToString(), text);
        Assert.DoesNotContain("do-not-leak", text);
        Assert.DoesNotContain("worker-secret", text);
        Assert.DoesNotContain("\"row\"", text);
    }

    [Fact]
    public async Task An_unknown_status_is_a_bad_request()
    {
        using var admin = _factory.CreateAuthenticatedClient(role: "Admin");

        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await admin.GetAsync("/api/system/jobs?status=Exploded")).StatusCode);
    }

    [Fact]
    public async Task A_users_own_job_list_still_excludes_other_users_jobs()
    {
        var ownerId = _factory.SeedUser(UserRole.Sales);
        var otherId = _factory.SeedUser(UserRole.Sales);
        var otherJobId = Guid.NewGuid();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.BackgroundJobs.Add(new BackgroundJob
            {
                Id = otherJobId,
                Type = "test.job",
                Status = JobStatuses.Failed,
                CreatedByUserId = otherId
            });
            await db.SaveChangesAsync();
        }

        using var owner = _factory.CreateAuthenticatedClient(ownerId);
        var mine = await owner.GetFromJsonAsync<JsonElement>("/api/jobs");

        Assert.DoesNotContain(
            mine.EnumerateArray(),
            job => job.GetProperty("id").GetGuid() == otherJobId);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/jobs/{otherJobId}")).StatusCode);
    }
}
