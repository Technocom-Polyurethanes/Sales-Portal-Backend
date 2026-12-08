using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using sales_portal.core.Chat;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using sales_portal.infrastructure;
using sales_portal.infrastructure.Contexts;
using Xunit;

namespace SalesPortal.Tests;

public class ChatStorageServiceTests
{
    private static ChatAttachment Attachment(
        ChatAttachmentKind kind, ChatAttachmentScope scope, long size, DateTimeOffset created, string? key = null)
    {
        return new ChatAttachment
        {
            UploaderId = Guid.NewGuid(),
            FileName = "file",
            ContentType = "application/octet-stream",
            SizeBytes = size,
            Kind = kind,
            Scope = scope,
            StorageKey = key ?? Guid.NewGuid().ToString("N"),
            CreatedAt = created,
            UpdatedAt = created
        };
    }

    private static ChatStorageService Create(AppDbContext db, IChatFileStore files) =>
        new(new Repository<ChatAttachment>(db), new Repository<ChatPurgeJob>(db), files);

    [Fact]
    public async Task Preview_filters_by_age_kind_scope_and_size()
    {
        using var db = new TestDatabase();
        var now = DateTimeOffset.UtcNow;
        db.Context.ChatAttachments.AddRange(
            Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Chat, 100, now.AddDays(-40)),
            Attachment(ChatAttachmentKind.Document, ChatAttachmentScope.Announcement, 500, now.AddDays(-100)),
            Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Announcement, 50, now.AddDays(-400)),
            Attachment(ChatAttachmentKind.Document, ChatAttachmentScope.Chat, 1000, now.AddDays(-10)));
        await db.Context.SaveChangesAsync();

        var service = Create(db.Context, new FakeChatFileStore());

        var images = await service.PreviewAsync(
            new ChatPurgeCriteriaDto { OlderThanDays = 30, Kinds = ["image"], Scopes = ["chat"] }, default);
        Assert.Equal(1, images.Files);
        Assert.Equal(100, images.Bytes);

        var all = await service.PreviewAsync(
            new ChatPurgeCriteriaDto { OlderThanDays = 30 }, default);
        Assert.Equal(3, all.Files);
        Assert.Equal(650, all.Bytes);

        var large = await service.PreviewAsync(
            new ChatPurgeCriteriaDto { OlderThanDays = 30, MinSizeBytes = 200 }, default);
        Assert.Equal(1, large.Files);
    }

    [Fact]
    public async Task Start_requires_confirm_and_only_one_job_at_a_time()
    {
        using var db = new TestDatabase();
        var service = Create(db.Context, new FakeChatFileStore());
        var admin = Guid.NewGuid();

        var missingConfirm = await Assert.ThrowsAsync<ChatException>(() => service.StartPurgeAsync(
            admin, new ChatPurgeRequestDto { OlderThanDays = 30, Confirm = false }, default));
        Assert.Equal("chat.unknown", missingConfirm.Code);

        await service.StartPurgeAsync(
            admin, new ChatPurgeRequestDto { OlderThanDays = 30, Confirm = true }, default);

        var busy = await Assert.ThrowsAsync<ChatException>(() => service.StartPurgeAsync(
            admin, new ChatPurgeRequestDto { OlderThanDays = 30, Confirm = true }, default));
        Assert.Equal(409, busy.StatusCode);
        Assert.Equal("chat.purge_in_progress", busy.Code);
    }

    [Fact]
    public async Task Run_purges_matching_files_and_completes_the_job()
    {
        using var db = new TestDatabase();
        var files = new FakeChatFileStore();
        var now = DateTimeOffset.UtcNow;
        var old = new[]
        {
            Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Chat, 10, now.AddDays(-40)),
            Attachment(ChatAttachmentKind.Document, ChatAttachmentScope.Announcement, 20, now.AddDays(-50)),
            Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Announcement, 30, now.AddDays(-60))
        };
        db.Context.ChatAttachments.AddRange(old);
        db.Context.ChatAttachments.Add(
            Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Chat, 99, now.AddDays(-1)));
        await db.Context.SaveChangesAsync();
        foreach (var attachment in old)
        {
            files.Files[attachment.StorageKey] = new byte[attachment.SizeBytes];
        }

        var service = Create(db.Context, files);
        var job = await service.StartPurgeAsync(
            Guid.NewGuid(), new ChatPurgeRequestDto { OlderThanDays = 30, Confirm = true }, default);

        await service.RunPendingJobAsync(default);

        var stored = await db.Context.ChatPurgeJobs.AsNoTracking().FirstAsync(item => item.Id == job.JobId);
        Assert.Equal(ChatPurgeStatus.Completed, stored.Status);
        Assert.Equal(3, stored.FilesTotal);
        Assert.Equal(3, stored.FilesDone);
        Assert.Equal(60, stored.BytesFreed);
        Assert.NotNull(stored.FinishedAt);
        Assert.Empty(files.Files);
        Assert.Equal(3, db.Context.ChatAttachments.Count(a => a.PurgedAt != null));
        Assert.Equal(1, db.Context.ChatAttachments.Count(a => a.PurgedAt == null));
    }

    [Fact]
    public async Task A_running_job_resumes_from_its_stored_criteria()    {
        using var db = new TestDatabase();
        var files = new FakeChatFileStore();
        var now = DateTimeOffset.UtcNow;
        var attachment = Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Chat, 40, now.AddDays(-90));
        db.Context.ChatAttachments.Add(attachment);
        db.Context.ChatPurgeJobs.Add(new ChatPurgeJob
        {
            RequestedBy = Guid.NewGuid(),
            Status = ChatPurgeStatus.Running,
            FilesTotal = 1,
            Criteria = JsonSerializer.Serialize(
                new ChatPurgeCriteriaDto { OlderThanDays = 30, Scopes = ["chat", "announcement"] },
                ChatStorageService.JsonOptions)
        });
        await db.Context.SaveChangesAsync();
        files.Files[attachment.StorageKey] = new byte[40];

        await Create(db.Context, files).RunPendingJobAsync(default);

        var job = await db.Context.ChatPurgeJobs.AsNoTracking().SingleAsync();
        Assert.Equal(ChatPurgeStatus.Completed, job.Status);
        Assert.Equal(1, job.FilesDone);
        Assert.Equal(40, job.BytesFreed);
        Assert.Empty(files.Files);
    }

    [Fact]
    public async Task A_failed_job_is_marked_and_a_new_job_resumes_the_rest()
    {
        using var db = new TestDatabase();
        var files = new FailingChatFileStore();
        var now = DateTimeOffset.UtcNow;
        var attachment = Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Chat, 40, now.AddDays(-90));
        db.Context.ChatAttachments.Add(attachment);
        await db.Context.SaveChangesAsync();
        files.Files[attachment.StorageKey] = new byte[40];

        var service = Create(db.Context, files);
        var job = await service.StartPurgeAsync(
            Guid.NewGuid(), new ChatPurgeRequestDto { OlderThanDays = 30, Confirm = true }, default);

        await Assert.ThrowsAsync<IOException>(() => service.RunPendingJobAsync(default));

        var failed = await db.Context.ChatPurgeJobs.AsNoTracking().FirstAsync(item => item.Id == job.JobId);
        Assert.Equal(ChatPurgeStatus.Failed, failed.Status);
        Assert.NotNull(failed.Error);
        // Never a raw path or file name in the admin-facing error.
        Assert.DoesNotContain(attachment.StorageKey, failed.Error!, StringComparison.OrdinalIgnoreCase);
        Assert.Null((await db.Context.ChatAttachments.AsNoTracking()
            .FirstAsync(item => item.Id == attachment.Id)).PurgedAt);

        files.Failing = false;
        var retry = await service.StartPurgeAsync(
            Guid.NewGuid(), new ChatPurgeRequestDto { OlderThanDays = 30, Confirm = true }, default);
        await service.RunPendingJobAsync(default);

        var completed = await db.Context.ChatPurgeJobs.AsNoTracking().FirstAsync(item => item.Id == retry.JobId);
        Assert.Equal(ChatPurgeStatus.Completed, completed.Status);
        Assert.Equal(1, completed.FilesDone);
        Assert.Equal(40, completed.BytesFreed);
    }

    [Fact]
    public async Task Stats_count_live_files_by_age_and_kind()
    {
        using var db = new TestDatabase();
        var now = DateTimeOffset.UtcNow;
        db.Context.ChatAttachments.AddRange(
            Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Chat, 10, now.AddDays(-40)),
            Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Chat, 20, now.AddDays(-100)),
            Attachment(ChatAttachmentKind.Document, ChatAttachmentScope.Chat, 30, now.AddDays(-10)));
        var purged = Attachment(ChatAttachmentKind.Image, ChatAttachmentScope.Chat, 99, now.AddDays(-40));
        purged.PurgedAt = now;
        db.Context.ChatAttachments.Add(purged);
        await db.Context.SaveChangesAsync();

        var stats = await Create(db.Context, new FakeChatFileStore()).GetStatsAsync(default);

        Assert.Equal(3, stats.TotalFiles);
        Assert.Equal(60, stats.TotalBytes);
        Assert.Equal(2, stats.ByKind.Image.Files);
        Assert.Equal(1, stats.ByKind.Document.Files);
        Assert.Equal(2, stats.ByAge[0].Files);
        Assert.Equal(1, stats.ByAge[1].Files);
    }
}
