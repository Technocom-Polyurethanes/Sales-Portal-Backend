using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using sales_portal.core.Configuration;
using sales_portal.core.Exceptions;
using sales_portal.core.Jobs;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.infrastructure.Jobs;
using Xunit;

namespace SalesPortal.Tests;

public class JobQueueTests
{
    private static readonly JobOptions Options = new()
    {
        MaxConcurrent = 1,
        LeaseSeconds = 60,
        MaxAttempts = 3,
        MaxQueueDepthPerUser = 20
    };

    [Theory]
    [InlineData(JobStatuses.Queued, JobStatuses.Running, true)]
    [InlineData(JobStatuses.Queued, JobStatuses.Cancelled, true)]
    [InlineData(JobStatuses.Retrying, JobStatuses.Running, true)]
    [InlineData(JobStatuses.Running, JobStatuses.Succeeded, true)]
    [InlineData(JobStatuses.Running, JobStatuses.Retrying, true)]
    [InlineData(JobStatuses.Interrupted, JobStatuses.Retrying, true)]
    [InlineData(JobStatuses.Failed, JobStatuses.Queued, true)]
    [InlineData(JobStatuses.Succeeded, JobStatuses.Running, false)]
    [InlineData(JobStatuses.Cancelled, JobStatuses.Queued, false)]
    [InlineData(JobStatuses.Queued, JobStatuses.Succeeded, false)]
    public void State_machine_allows_only_declared_transitions(string from, string to, bool allowed)
    {
        Assert.Equal(allowed, JobState.CanTransition(from, to));
        if (!allowed)
        {
            Assert.Throws<InvalidOperationException>(() => JobState.EnsureTransition(from, to));
        }
    }

    [Fact]
    public async Task Enqueue_lists_cancels_and_retries_only_the_owners_job()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db);

        var job = await store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None);

        var listed = await store.ListMineAsync(basics.User.Id, 10, CancellationToken.None);
        Assert.Single(listed);
        Assert.Empty(await store.ListMineAsync(basics.SecondUser.Id, 10, CancellationToken.None));
        Assert.Null(await store.GetMineAsync(job.Id, basics.SecondUser.Id, CancellationToken.None));

        Assert.True(await store.RequestCancelAsync(job.Id, basics.User.Id, CancellationToken.None));
        var cancelled = await store.GetMineAsync(job.Id, basics.User.Id, CancellationToken.None);
        Assert.Equal(JobStatuses.Cancelled, cancelled!.Status);

        var notification = Assert.Single(db.Context.Notifications);
        Assert.Equal(basics.User.Id, notification.RecipientUserId);
        Assert.Equal(sales_portal.core.Notifications.NotificationTypes.JobCancelled, notification.Type);

        var retried = await store.RetryAsync(job.Id, basics.User.Id, CancellationToken.None);
        Assert.NotNull(retried);
        Assert.Equal(JobStatuses.Queued, retried!.Status);
        Assert.Equal(0, retried.Attempt);
    }

    [Fact]
    public async Task A_claim_sets_a_lease_and_a_terminal_write_stores_one_notification()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db);
        var job = await store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None);

        var claimed = await store.ClaimNextAsync("worker-1", DateTimeOffset.UtcNow, CancellationToken.None);

        Assert.NotNull(claimed);
        Assert.Equal(job.Id, claimed!.Id);
        Assert.Equal(JobStatuses.Running, claimed.Status);
        Assert.Equal(1, claimed.Attempt);
        Assert.Equal("worker-1", claimed.LockedBy);
        Assert.NotNull(claimed.LeaseExpiresAt);

        Assert.True(await store.HeartbeatAsync(
            job.Id, "worker-1", DateTimeOffset.UtcNow, TimeSpan.FromSeconds(60), 40, "Half way",
            CancellationToken.None));

        var rows = await store.CompleteAsync(
            job.Id, "worker-1", JobStatuses.Succeeded, "{\"ok\":true}", null, null,
            DateTimeOffset.UtcNow, CancellationToken.None);

        var notification = Assert.Single(rows);
        Assert.Equal(basics.User.Id, notification.RecipientUserId);
        Assert.Equal(sales_portal.core.Notifications.NotificationTypes.JobSucceeded, notification.Type);

        var done = await store.GetMineAsync(job.Id, basics.User.Id, CancellationToken.None);
        Assert.Equal(JobStatuses.Succeeded, done!.Status);
        Assert.Equal(100, done.ProgressPercent);
        Assert.Empty(await store.CompleteAsync(
            job.Id, "worker-1", JobStatuses.Failed, null, "x", "y",
            DateTimeOffset.UtcNow, CancellationToken.None));
    }

    [Fact]
    public async Task Enqueue_with_the_same_key_returns_the_same_job()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db);

        var first = await store.EnqueueAsync(
            "test.job", "{}", basics.User.Id, "same", CancellationToken.None);
        var second = await store.EnqueueAsync(
            "test.job", "{}", basics.User.Id, "same", CancellationToken.None);

        Assert.Equal(first.Id, second.Id);
        Assert.Single(db.Context.BackgroundJobs);
    }

    [Fact]
    public async Task Queue_depth_limit_rejects_another_unfinished_job()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db, new JobOptions { MaxQueueDepthPerUser = 1 });

        await store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None);

        await Assert.ThrowsAsync<QueueFullException>(() =>
            store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None));
    }

    [Fact]
    public async Task Recovery_fails_an_expired_job_that_has_no_attempts_left()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db, new JobOptions { MaxAttempts = 1 });
        var job = await store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None);

        await store.ClaimNextAsync("worker-1", DateTimeOffset.UtcNow, CancellationToken.None);

        var running = await db.Context.BackgroundJobs.FirstAsync(row => row.Id == job.Id);
        running.LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.Context.SaveChangesAsync();

        Assert.Equal(1, await store.RecoverAsync(DateTimeOffset.UtcNow, CancellationToken.None));

        var failed = await store.GetMineAsync(job.Id, basics.User.Id, CancellationToken.None);
        Assert.Equal(JobStatuses.Failed, failed!.Status);
        Assert.Equal(JobErrorCodes.Interrupted, failed.ErrorCode);
        Assert.Single(db.Context.Notifications);
    }

    private static BackgroundJobStore CreateStore(TestDatabase db, JobOptions? options = null) =>
        new(db.Context, Microsoft.Extensions.Options.Options.Create(options ?? Options));
}
