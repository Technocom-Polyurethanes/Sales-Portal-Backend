using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using sales_portal.core.Configuration;
using sales_portal.core.Exceptions;
using sales_portal.core.Jobs;
using sales_portal.domain.Enums;
using sales_portal.domain.Jobs;
using sales_portal.domain.Models;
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

    [Fact]
    public async Task Recovery_retries_an_expired_job_and_keeps_its_checkpoint_for_the_next_attempt()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db);
        var job = await store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None);
        var startedAt = DateTimeOffset.UtcNow;

        await store.ClaimNextAsync("worker-1", startedAt, CancellationToken.None);
        await ExpireLeaseAsync(db, job.Id, "{\"row\":40}");

        var recoveredAt = startedAt.AddMinutes(5);
        Assert.Equal(1, await store.RecoverAsync(recoveredAt, CancellationToken.None));

        var waiting = await store.GetMineAsync(job.Id, basics.User.Id, CancellationToken.None);
        Assert.Equal(JobStatuses.Retrying, waiting!.Status);
        Assert.Equal(JobErrorCodes.Interrupted, waiting.ErrorCode);
        Assert.Empty(db.Context.Notifications);

        var next = await store.ClaimNextAsync(
            "worker-2", recoveredAt.AddSeconds(1), CancellationToken.None);

        Assert.NotNull(next);
        Assert.Equal(2, next!.Attempt);
        Assert.Equal("worker-2", next.LockedBy);
        Assert.Equal("{\"row\":40}", next.Checkpoint);
    }

    [Fact]
    public async Task A_graceful_shutdown_releases_the_job_and_recovery_makes_it_retryable_at_once()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db);
        var job = await store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None);
        var now = DateTimeOffset.UtcNow;
        await store.ClaimNextAsync("worker-1", now, CancellationToken.None);

        // Only the worker that holds the lease can release it.
        await store.ReleaseAsync(
            job.Id, "worker-2", JobErrorCodes.Interrupted, "stop", now, CancellationToken.None);
        Assert.Equal(
            JobStatuses.Running,
            (await store.GetMineAsync(job.Id, basics.User.Id, CancellationToken.None))!.Status);

        await store.ReleaseAsync(
            job.Id, "worker-1", JobErrorCodes.Interrupted, "The server is shutting down.",
            now, CancellationToken.None);

        var released = await store.GetMineAsync(job.Id, basics.User.Id, CancellationToken.None);
        Assert.Equal(JobStatuses.Interrupted, released!.Status);
        Assert.Null(await store.ClaimNextAsync("worker-2", now.AddSeconds(1), CancellationToken.None));

        Assert.Equal(1, await store.RecoverAsync(now.AddSeconds(1), CancellationToken.None));
        var again = await store.ClaimNextAsync("worker-2", now.AddSeconds(2), CancellationToken.None);

        Assert.NotNull(again);
        Assert.Equal(2, again!.Attempt);
        Assert.Empty(db.Context.Notifications);
    }

    [Fact]
    public async Task A_worker_that_lost_its_lease_can_neither_heartbeat_nor_finish_the_job()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db);
        var job = await store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None);
        var startedAt = DateTimeOffset.UtcNow;

        await store.ClaimNextAsync("worker-1", startedAt, CancellationToken.None);
        // While it is running nobody else can claim it.
        Assert.Null(await store.ClaimNextAsync("worker-2", startedAt, CancellationToken.None));

        await ExpireLeaseAsync(db, job.Id);
        var recoveredAt = startedAt.AddMinutes(5);
        await store.RecoverAsync(recoveredAt, CancellationToken.None);
        await store.ClaimNextAsync("worker-2", recoveredAt.AddSeconds(1), CancellationToken.None);

        var late = recoveredAt.AddMinutes(1);
        Assert.False(await store.HeartbeatAsync(
            job.Id, "worker-1", late, TimeSpan.FromSeconds(60), 90, "late", CancellationToken.None));
        Assert.Empty(await store.CompleteAsync(
            job.Id, "worker-1", JobStatuses.Succeeded, "{}", null, null, late, CancellationToken.None));

        var current = await store.GetMineAsync(job.Id, basics.User.Id, CancellationToken.None);
        Assert.Equal(JobStatuses.Running, current!.Status);
        Assert.Empty(db.Context.Notifications);

        var finished = await store.CompleteAsync(
            job.Id, "worker-2", JobStatuses.Succeeded, "{}", null, null,
            late.AddMinutes(1), CancellationToken.None);
        Assert.Single(finished);
    }

    [Fact]
    public async Task A_scheduled_retry_waits_for_its_backoff_before_it_can_be_claimed()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db);
        var job = await store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None);
        var now = DateTimeOffset.UtcNow;
        await store.ClaimNextAsync("worker-1", now, CancellationToken.None);

        Assert.True(await store.ScheduleRetryAsync(
            job.Id, "worker-1", now.AddMinutes(10), JobErrorCodes.TransientDatabase,
            "The database was unreachable.", CancellationToken.None));

        var waiting = await store.GetMineAsync(job.Id, basics.User.Id, CancellationToken.None);
        Assert.Equal(JobStatuses.Retrying, waiting!.Status);
        Assert.Equal(JobErrorCodes.TransientDatabase, waiting.ErrorCode);
        Assert.Null(await store.ClaimNextAsync("worker-2", now.AddMinutes(9), CancellationToken.None));

        var next = await store.ClaimNextAsync("worker-2", now.AddMinutes(11), CancellationToken.None);
        Assert.NotNull(next);
        Assert.Equal(2, next!.Attempt);
        Assert.Empty(db.Context.Notifications);
    }

    [Fact]
    public async Task A_job_that_keeps_losing_its_worker_fails_once_after_its_last_attempt()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db, new JobOptions { MaxAttempts = 2 });
        var job = await store.EnqueueAsync("test.job", "{}", basics.User.Id, null, CancellationToken.None);
        var start = DateTimeOffset.UtcNow;

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var claimed = await store.ClaimNextAsync(
                $"worker-{attempt}", start.AddMinutes(attempt * 10), CancellationToken.None);
            Assert.Equal(attempt, claimed!.Attempt);

            await ExpireLeaseAsync(db, job.Id);
            Assert.Equal(1, await store.RecoverAsync(
                start.AddMinutes(attempt * 10 + 5), CancellationToken.None));
        }

        var failed = await store.GetMineAsync(job.Id, basics.User.Id, CancellationToken.None);
        Assert.Equal(JobStatuses.Failed, failed!.Status);
        Assert.Equal(JobErrorCodes.Interrupted, failed.ErrorCode);
        Assert.Single(db.Context.Notifications);
        Assert.Null(await store.ClaimNextAsync("worker-3", start.AddHours(1), CancellationToken.None));
        Assert.Equal(0, await store.RecoverAsync(start.AddHours(2), CancellationToken.None));
        Assert.Single(db.Context.Notifications);
    }

    [Fact]
    public async Task Purge_removes_only_old_finished_jobs()
    {
        using var db = new TestDatabase();
        var basics = TestFactory.SeedBasics(db.Context);
        var store = CreateStore(db);
        var now = DateTimeOffset.UtcNow;

        db.Context.BackgroundJobs.AddRange(
            new BackgroundJob
            {
                Type = "test.job",
                Status = JobStatuses.Succeeded,
                CreatedByUserId = basics.User.Id,
                FinishedAt = now.AddDays(-40)
            },
            new BackgroundJob
            {
                Type = "test.job",
                Status = JobStatuses.Failed,
                CreatedByUserId = basics.User.Id,
                FinishedAt = now.AddDays(-1)
            },
            new BackgroundJob
            {
                Type = "test.job",
                Status = JobStatuses.Running,
                CreatedByUserId = basics.User.Id
            });
        await db.Context.SaveChangesAsync();

        Assert.Equal(1, await store.PurgeAsync(now.AddDays(-30), 100, CancellationToken.None));

        var left = await db.Context.BackgroundJobs.Select(job => job.Status).ToListAsync();
        Assert.Equal(2, left.Count);
        Assert.DoesNotContain(JobStatuses.Succeeded, left);
    }

    private static async Task ExpireLeaseAsync(TestDatabase db, Guid id, string? checkpoint = null)
    {
        var row = await db.Context.BackgroundJobs.FirstAsync(job => job.Id == id);
        row.LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
        if (checkpoint is not null) row.Checkpoint = checkpoint;
        await db.Context.SaveChangesAsync();
    }

    private static BackgroundJobStore CreateStore(TestDatabase db, JobOptions? options = null) =>
        new(db.Context, Microsoft.Extensions.Options.Options.Create(options ?? Options));
}
