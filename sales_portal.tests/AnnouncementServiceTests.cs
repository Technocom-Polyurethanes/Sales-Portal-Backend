using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using sales_portal.core.Configuration;
using sales_portal.core.DTOs;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using sales_portal.infrastructure;
using sales_portal.infrastructure.Chat;
using sales_portal.infrastructure.Contexts;
using Xunit;

namespace SalesPortal.Tests;

public class AnnouncementServiceTests
{
    private static AnnouncementService CreateService(AppDbContext db, RecordingChatNotifier notifier) =>
        new(new Repository<Announcement>(db),
            new Repository<User>(db),
            new Repository<ChatAttachment>(db),
            new AnnouncementStore(db),
            notifier);

    [Fact]
    public async Task Create_reaches_every_active_user_and_only_them()
    {
        using var db = new TestDatabase();
        var notifier = new RecordingChatNotifier();
        var service = CreateService(db.Context, notifier);
        var admin = ChatTestFactory.AddUser(db.Context, "Admin User", role: UserRole.Admin);
        var first = ChatTestFactory.AddUser(db.Context, "First User");
        ChatTestFactory.AddUser(db.Context, "Second User");
        ChatTestFactory.AddUser(db.Context, "Inactive User", active: false);

        var announcement = await service.CreateAsync(
            admin.Id, new CreateAnnouncementDto { Body = "  Hello everyone  " }, default);

        Assert.Equal("Hello everyone", announcement.Body);
        Assert.Equal(3, db.Context.AnnouncementReceipts.Count());
        Assert.DoesNotContain(notifier.Announcements, item => item.UserId == Guid.Empty);
        Assert.Equal(3, notifier.Announcements.Count);
        Assert.Contains(notifier.Announcements, item => item.UserId == first.Id);
    }

    [Fact]
    public async Task List_marks_delivered_and_read_clears_the_unread_count()
    {
        using var db = new TestDatabase();
        var notifier = new RecordingChatNotifier();
        var service = CreateService(db.Context, notifier);
        var admin = ChatTestFactory.AddUser(db.Context, "Admin User", role: UserRole.Admin);
        var user = ChatTestFactory.AddUser(db.Context, "User One");

        var announcement = await service.CreateAsync(
            admin.Id, new CreateAnnouncementDto { Body = "News" }, default);

        var list = await service.ListAsync(user.Id, null, 30, default);
        Assert.Single(list.Items);
        Assert.Null(list.Items[0].ReadAt);
        Assert.Equal(1, list.UnreadCount);
        Assert.NotNull(db.Context.AnnouncementReceipts
            .Single(r => r.UserId == user.Id && r.AnnouncementId == announcement.Id).DeliveredAt);

        await service.MarkReadAsync(user.Id, new AnnouncementReadRequestDto
        {
            Ids = new List<Guid> { announcement.Id }
        }, default);

        list = await service.ListAsync(user.Id, null, 30, default);
        Assert.NotNull(list.Items[0].ReadAt);
        Assert.Equal(0, list.UnreadCount);
        Assert.Contains(notifier.AnnouncementReceipts, item => item.AnnouncementId == announcement.Id);
    }

    [Fact]
    public async Task Later_created_user_sees_nothing_but_can_read_nothing_either()
    {
        using var db = new TestDatabase();
        var service = CreateService(db.Context, new RecordingChatNotifier());
        var admin = ChatTestFactory.AddUser(db.Context, "Admin User", role: UserRole.Admin);
        await service.CreateAsync(admin.Id, new CreateAnnouncementDto { Body = "Before you" }, default);

        // The mock in-memory database stamps CreatedAt on save, so the new user is later.
        await Task.Delay(10);
        var newcomer = ChatTestFactory.AddUser(db.Context, "New User");
        await service.CreateAsync(admin.Id, new CreateAnnouncementDto { Body = "After you" }, default);

        var list = await service.ListAsync(newcomer.Id, null, 30, default);
        Assert.Single(list.Items);
        Assert.Equal("After you", list.Items[0].Body);
        // The receipt for the newer announcement exists and is unread; the older one is invisible.
        Assert.Equal(1, list.UnreadCount);
    }

    [Fact]
    public async Task Receipts_report_seen_counts()
    {
        using var db = new TestDatabase();
        var service = CreateService(db.Context, new RecordingChatNotifier());
        var admin = ChatTestFactory.AddUser(db.Context, "Admin User", role: UserRole.Admin);
        var user = ChatTestFactory.AddUser(db.Context, "User One");
        ChatTestFactory.AddUser(db.Context, "User Two");

        var announcement = await service.CreateAsync(
            admin.Id, new CreateAnnouncementDto { Body = "News" }, default);
        await service.MarkReadAsync(user.Id, new AnnouncementReadRequestDto
        {
            Ids = new List<Guid> { announcement.Id }
        }, default);

        var receipts = await service.GetReceiptsAsync(announcement.Id, default);
        Assert.Equal(3, receipts.Total);
        Assert.Equal(1, receipts.Read);
        Assert.Equal(3, receipts.Users.Count);
        Assert.Contains(receipts.Users, row => row.Id == user.Id && row.ReadAt is not null);
    }

    [Fact]
    public async Task Attachment_moves_to_announcement_scope_and_recipients_can_read_it()
    {
        using var db = new TestDatabase();
        var notifier = new RecordingChatNotifier();
        var announcements = CreateService(db.Context, notifier);
        var files = new FakeChatFileStore();
        var store = new InMemoryChatStore(db.Context);
        var attachments = new ChatAttachmentService(
            new Repository<ChatAttachment>(db.Context),
            new Repository<ChatMessage>(db.Context),
            store,
            new AnnouncementStore(db.Context),
            files,
            Options.Create(new ChatStorageOptions
            {
                StoragePath = Path.GetTempPath(),
                MinFreeDiskBytes = 0
            }));

        var admin = ChatTestFactory.AddUser(db.Context, "Admin User", role: UserRole.Admin);
        var user = ChatTestFactory.AddUser(db.Context, "User One");

        await using var content = new MemoryStream(
            new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31, 0x2E, 0x34 });
        var attachment = await attachments.UploadAsync(
            admin.Id, content, content.Length, "note.pdf", "application/pdf", null, 0, null, null, default);

        await announcements.CreateAsync(
            admin.Id, new CreateAnnouncementDto { Body = "See attached", AttachmentId = attachment.Id }, default);

        // Created after the announcement: no receipt, so the attachment is not theirs.
        var stranger = ChatTestFactory.AddUser(db.Context, "Stranger User");

        var stored = await db.Context.ChatAttachments.FirstAsync(item => item.Id == attachment.Id);
        Assert.Equal(ChatAttachmentScope.Announcement, stored.Scope);
        Assert.Equal(ChatAttachmentStatus.Attached, stored.Status);

        var file = await attachments.OpenAsync(user.Id, attachment.Id, false, default);
        Assert.Equal("application/pdf", file.ContentType);
        Assert.False(file.Inline);

        var denied = await Assert.ThrowsAsync<sales_portal.core.Exceptions.ChatException>(
            () => attachments.OpenAsync(stranger.Id, attachment.Id, false, default));
        Assert.Equal(404, denied.StatusCode);
    }
}
