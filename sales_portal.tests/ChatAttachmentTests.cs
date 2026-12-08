using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using sales_portal.core.Chat;
using sales_portal.core.Configuration;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using sales_portal.infrastructure;
using sales_portal.infrastructure.Chat;
using sales_portal.infrastructure.Contexts;
using Xunit;

namespace SalesPortal.Tests;

public class ChatFileTypesTests
{
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2];
    private static readonly byte[] Zip = [0x50, 0x4B, 0x03, 0x04, 1, 2];
    private static readonly byte[] Pdf = [0x25, 0x50, 0x44, 0x46, 1, 2];

    [Fact]
    public async Task Storage_keys_cannot_escape_the_root()
    {
        var root = Path.Combine(Path.GetTempPath(), $"chat-store-{Guid.NewGuid():N}");
        try
        {
            var store = new LocalDiskChatFileStore(Options.Create(new ChatStorageOptions
            {
                StoragePath = root
            }));

            await using var content = new MemoryStream([1, 2, 3]);
            await store.SaveAsync("2026/12/abc", content);
            await using (var stream = await store.OpenReadAsync("2026/12/abc"))
            {
                Assert.NotNull(stream);
            }

            await Assert.ThrowsAsync<InvalidOperationException>(() => store.OpenReadAsync("../../evil.txt"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.OpenReadAsync("a\\..\\..\\b"));
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.SaveAsync("../x", content));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Theory]
    [InlineData("chat-storage")]
    [InlineData("..\\chat-storage")]
    [InlineData("../chat-storage")]
    public void Relative_storage_paths_resolve_beside_the_app_folder(string configured)
    {
        var site = Path.Combine(Path.GetTempPath(), "site");

        var resolved = ChatStorageOptions.ResolvePath(configured, Path.Combine(site, "wwwroot"));

        Assert.Equal(Path.GetFullPath(Path.Combine(site, "chat-storage")), resolved);
    }

    [Fact]
    public void Absolute_and_empty_storage_paths_are_left_alone()
    {
        var absolute = Path.Combine(Path.GetTempPath(), "files");

        Assert.Equal(absolute, ChatStorageOptions.ResolvePath(absolute, Path.GetTempPath()));
        Assert.Equal("", ChatStorageOptions.ResolvePath("", Path.GetTempPath()));
    }

    [Fact]
    public void Storage_path_must_be_an_absolute_folder()
    {
        Assert.Throws<InvalidOperationException>(() => new LocalDiskChatFileStore(
            Options.Create(new ChatStorageOptions { StoragePath = "relative/folder" })));
        Assert.Throws<InvalidOperationException>(() => new LocalDiskChatFileStore(
            Options.Create(new ChatStorageOptions { StoragePath = "" })));
    }

    [Fact]
    public void Magic_bytes_win_over_the_extension()
    {
        var detected = ChatFileTypes.Detect(Png, "photo.txt");
        Assert.NotNull(detected);
        Assert.Equal(ChatAttachmentKind.Image, detected!.Value.Kind);
        Assert.Equal("image/png", detected.Value.ContentType);
    }

    [Fact]
    public void Zip_office_files_need_their_extension()
    {
        Assert.Equal("application/pdf", ChatFileTypes.Detect(Pdf, "a.pdf")!.Value.ContentType);
        Assert.Null(ChatFileTypes.Detect(Zip, "a.exe"));
        Assert.Equal(
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ChatFileTypes.Detect(Zip, "a.docx")!.Value.ContentType);
    }

    [Fact]
    public void Svg_is_rejected()
    {
        var svg = System.Text.Encoding.UTF8.GetBytes("<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>");
        Assert.Null(ChatFileTypes.Detect(svg, "image.svg"));
        Assert.Null(ChatFileTypes.DetectImage(svg));
    }

    [Fact]
    public void File_names_lose_their_path_and_control_characters()
    {
        Assert.Equal("x.txt", ChatFileTypes.SanitizeFileName("../../x.txt"));
        Assert.Equal("b.txt", ChatFileTypes.SanitizeFileName("a\\..\\b.txt"));
        Assert.Equal("ab.txt", ChatFileTypes.SanitizeFileName("a\u0000b.txt"));
        Assert.True(ChatFileTypes.SanitizeFileName(new string('x', 300) + ".pdf").Length <= 150);
    }
}

public class ChatAttachmentServiceTests
{
    private static MemoryStream Png(int extra = 8)
    {
        var bytes = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        bytes.AddRange(Enumerable.Repeat((byte)7, extra));
        return new MemoryStream(bytes.ToArray());
    }

    private static ChatAttachmentService CreateService(
        AppDbContext db, FakeChatFileStore files, InMemoryChatStore store)
    {
        return new ChatAttachmentService(
            new Repository<ChatAttachment>(db),
            new Repository<ChatMessage>(db),
            store,
            new AnnouncementStore(db),
            files,
            Options.Create(new ChatStorageOptions
            {
                StoragePath = Path.GetTempPath(),
                MinFreeDiskBytes = 100
            }));
    }

    [Fact]
    public async Task Upload_detects_the_type_and_the_uploader_can_read_it_while_pending()
    {
        using var db = new TestDatabase();
        var files = new FakeChatFileStore();
        var store = new InMemoryChatStore(db.Context);
        var service = CreateService(db.Context, files, store);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");

        await using var content = Png();
        var attachment = await service.UploadAsync(
            me.Id, content, content.Length, "..\\..\\photo.txt", "text/plain", null, 0, null, null, default);

        Assert.Equal("image/png", attachment.ContentType);
        Assert.Equal("photo.txt", attachment.FileName);
        Assert.False(attachment.Purged);
        Assert.Single(files.Files);

        var file = await service.OpenAsync(me.Id, attachment.Id, false, default);
        Assert.Equal("image/png", file.ContentType);
        Assert.True(file.Inline);
    }

    [Fact]
    public async Task Peer_can_read_after_the_message_but_a_stranger_cannot()
    {
        using var db = new TestDatabase();
        var files = new FakeChatFileStore();
        var store = new InMemoryChatStore(db.Context);
        var service = CreateService(db.Context, files, store);
        var (chat, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");
        var stranger = ChatTestFactory.AddUser(db.Context, "Stranger User");

        await using var content = Png();
        var attachment = await service.UploadAsync(
            me.Id, content, content.Length, "photo.png", "image/png", null, 0, 10, 20, default);

        var sent = await chat.SendMessageAsync(me.Id, new SendMessageRequestDto
        {
            RecipientUserId = peer.Id,
            ClientMessageId = Guid.NewGuid(),
            Kind = "image",
            AttachmentId = attachment.Id
        }, default);

        Assert.Equal(attachment.Id, sent.Message.Attachment!.Id);
        await service.OpenAsync(peer.Id, attachment.Id, false, default);

        var denied = await Assert.ThrowsAsync<ChatException>(
            () => service.OpenAsync(stranger.Id, attachment.Id, false, default));
        Assert.Equal(404, denied.StatusCode);
        Assert.Equal("chat.attachment_not_found", denied.Code);

        // Admin has no route to a private attachment either.
        var admin = ChatTestFactory.AddUser(db.Context, "Admin User", role: UserRole.Admin);
        var adminDenied = await Assert.ThrowsAsync<ChatException>(
            () => service.OpenAsync(admin.Id, attachment.Id, false, default));
        Assert.Equal(404, adminDenied.StatusCode);
    }

    [Fact]
    public async Task Rejected_types_sizes_and_a_full_disk()
    {
        using var db = new TestDatabase();
        var files = new FakeChatFileStore();
        var service = CreateService(db.Context, files, new InMemoryChatStore(db.Context));
        var me = ChatTestFactory.AddUser(db.Context, "Me User");

        await using var svg = new MemoryStream(
            System.Text.Encoding.UTF8.GetBytes("<svg></svg>"));
        var type = await Assert.ThrowsAsync<ChatException>(() => service.UploadAsync(
            me.Id, svg, svg.Length, "x.svg", "image/svg+xml", null, 0, null, null, default));
        Assert.Equal("chat.attachment_type_not_allowed", type.Code);

        await using var big = Png();
        var size = await Assert.ThrowsAsync<ChatException>(() => service.UploadAsync(
            me.Id, big, ChatFileTypes.MaxFileBytes + 1, "x.png", "image/png", null, 0, null, null, default));
        Assert.Equal("chat.attachment_too_large", size.Code);

        files.AvailableFreeBytes = 50;
        await using var small = Png();
        var full = await Assert.ThrowsAsync<ChatException>(() => service.UploadAsync(
            me.Id, small, small.Length, "x.png", "image/png", null, 0, null, null, default));
        Assert.Equal(507, full.StatusCode);
        Assert.Equal("chat.storage_full", full.Code);
    }

    [Fact]
    public async Task Purged_file_returns_410()
    {
        using var db = new TestDatabase();
        var files = new FakeChatFileStore();
        var service = CreateService(db.Context, files, new InMemoryChatStore(db.Context));
        var me = ChatTestFactory.AddUser(db.Context, "Me User");

        await using var content = Png();
        var attachment = await service.UploadAsync(
            me.Id, content, content.Length, "photo.png", "image/png", null, 0, null, null, default);

        var stored = await db.Context.ChatAttachments.FirstAsync(a => a.Id == attachment.Id);
        stored.PurgedAt = DateTimeOffset.UtcNow;
        await db.Context.SaveChangesAsync();

        var gone = await Assert.ThrowsAsync<ChatException>(
            () => service.OpenAsync(me.Id, attachment.Id, false, default));
        Assert.Equal(410, gone.StatusCode);
        Assert.Equal("chat.attachment_purged", gone.Code);
    }

    [Fact]
    public async Task Cleanup_removes_old_pending_uploads_and_their_files()
    {
        using var db = new TestDatabase();
        var files = new FakeChatFileStore();
        var service = CreateService(db.Context, files, new InMemoryChatStore(db.Context));
        var me = ChatTestFactory.AddUser(db.Context, "Me User");

        var old = DateTimeOffset.UtcNow.AddHours(-2);
        var attachment = new ChatAttachment
        {
            UploaderId = me.Id,
            FileName = "photo.png",
            ContentType = "image/png",
            SizeBytes = 8,
            Kind = ChatAttachmentKind.Image,
            Status = ChatAttachmentStatus.Pending,
            Scope = ChatAttachmentScope.Chat,
            StorageKey = "2026/12/old",
            CreatedAt = old,
            UpdatedAt = old
        };
        db.Context.ChatAttachments.Add(attachment);
        await db.Context.SaveChangesAsync();
        files.Files[attachment.StorageKey] = new byte[8];

        var cleaned = await service.CleanupPendingAsync(DateTimeOffset.UtcNow.AddHours(-1), default);
        Assert.Equal(1, cleaned);
        Assert.Empty(files.Files);
        Assert.Empty(db.Context.ChatAttachments);
    }
}
