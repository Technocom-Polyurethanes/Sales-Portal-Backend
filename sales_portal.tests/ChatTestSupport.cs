using Microsoft.EntityFrameworkCore;
using sales_portal.core.Chat;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;
using sales_portal.infrastructure;
using sales_portal.infrastructure.Contexts;

namespace SalesPortal.Tests;

/// <summary>
/// A plain-EF <see cref="IChatStore"/> for the in-memory service tests. The Postgres-specific
/// behaviour (row locks, ON CONFLICT, range updates) is covered by ChatStorePostgresTests.
/// </summary>
internal sealed class InMemoryChatStore : IChatStore
{
    private readonly AppDbContext _db;

    public InMemoryChatStore(AppDbContext db) => _db = db;

    public async Task<ChatConversation> GetOrCreateDirectConversationAsync(
        Guid userA, Guid userB, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var (first, second) = userA.CompareTo(userB) <= 0 ? (userA, userB) : (userB, userA);
        var key = $"{first}:{second}";
        var conversation = await _db.ChatConversations
            .FirstOrDefaultAsync(c => c.DirectKey == key, cancellationToken);
        if (conversation is null)
        {
            conversation = new ChatConversation { DirectKey = key, CreatedAt = now, UpdatedAt = now };
            _db.ChatConversations.Add(conversation);
            await _db.SaveChangesAsync(cancellationToken);
        }

        foreach (var userId in new[] { userA, userB })
        {
            if (await _db.ChatParticipants.AnyAsync(
                p => p.ConversationId == conversation.Id && p.UserId == userId, cancellationToken))
            {
                continue;
            }

            _db.ChatParticipants.Add(new ChatParticipant
            {
                ConversationId = conversation.Id,
                UserId = userId,
                JoinedAt = now
            });
            await _db.SaveChangesAsync(cancellationToken);
        }

        return conversation;
    }

    public async Task<ChatConversation> AppendMessageAsync(
        ChatMessage message, Guid? attachAttachmentId, IReadOnlyCollection<Guid> offerIds,
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        if (await _db.ChatMessages.AnyAsync(
            m => m.SenderId == message.SenderId && m.ClientMessageId == message.ClientMessageId,
            cancellationToken))
        {
            throw new DuplicateChatMessageException();
        }

        var conversation = await _db.ChatConversations
            .FirstAsync(c => c.Id == message.ConversationId, cancellationToken);
        conversation.LastSeq++;
        conversation.LastMessageAt = now;
        conversation.UpdatedAt = now;

        message.Seq = conversation.LastSeq;
        message.CreatedAt = now;
        _db.ChatMessages.Add(message);
        foreach (var offerId in offerIds.Distinct())
        {
            _db.ChatMessageOffers.Add(new ChatMessageOffer { MessageId = message.Id, OfferId = offerId });
        }

        var sender = await _db.ChatParticipants.FirstAsync(
            p => p.ConversationId == message.ConversationId && p.UserId == message.SenderId,
            cancellationToken);
        sender.LastDeliveredSeq = Math.Max(sender.LastDeliveredSeq, message.Seq);
        sender.LastReadSeq = Math.Max(sender.LastReadSeq, message.Seq);

        if (attachAttachmentId is { } attachmentId)
        {
            var attachment = await _db.ChatAttachments.FirstAsync(
                a => a.Id == attachmentId, cancellationToken);
            if (attachment.Status != ChatAttachmentStatus.Pending)
            {
                throw new AttachmentAlreadyUsedException();
            }

            attachment.Status = ChatAttachmentStatus.Attached;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return conversation;
    }

    public async Task<int> MarkDeliveredAsync(
        Guid conversationId, Guid recipientUserId, long upToSeq, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var messages = await _db.ChatMessages
            .Where(m => m.ConversationId == conversationId && m.Seq <= upToSeq &&
                        m.SenderId != recipientUserId && m.DeliveredAt == null)
            .ToListAsync(cancellationToken);
        foreach (var message in messages) message.DeliveredAt = now;

        await AdvanceAsync(conversationId, recipientUserId, upToSeq, read: false, now, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return messages.Count;
    }

    public async Task<int> MarkReadAsync(
        Guid conversationId, Guid recipientUserId, long upToSeq, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var messages = await _db.ChatMessages
            .Where(m => m.ConversationId == conversationId && m.Seq <= upToSeq &&
                        m.SenderId != recipientUserId && m.ReadAt == null)
            .ToListAsync(cancellationToken);
        foreach (var message in messages)
        {
            message.DeliveredAt ??= now;
            message.ReadAt = now;
        }

        await AdvanceAsync(conversationId, recipientUserId, upToSeq, read: true, now, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        return messages.Count;
    }

    private async Task AdvanceAsync(
        Guid conversationId, Guid userId, long upToSeq, bool read, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var participant = await _db.ChatParticipants.FirstAsync(
            p => p.ConversationId == conversationId && p.UserId == userId, cancellationToken);
        participant.LastDeliveredSeq = Math.Max(participant.LastDeliveredSeq, upToSeq);
        if (read) participant.LastReadSeq = Math.Max(participant.LastReadSeq, upToSeq);

        var conversation = await _db.ChatConversations.FirstAsync(
            c => c.Id == conversationId, cancellationToken);
        conversation.UpdatedAt = now;
    }

    public Task<ChatParticipant?> FindParticipantAsync(
        Guid conversationId, Guid userId, CancellationToken cancellationToken = default) =>
        _db.ChatParticipants.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ConversationId == conversationId && p.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<ChatParticipant>> GetParticipantsAsync(
        IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken = default) =>
        await _db.ChatParticipants.AsNoTracking()
            .Where(p => conversationIds.Contains(p.ConversationId))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> GetConversationIdsForUserAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        await _db.ChatParticipants.AsNoTracking()
            .Where(p => p.UserId == userId)
            .Select(p => p.ConversationId)
            .ToListAsync(cancellationToken);

    public async Task<Dictionary<Guid, List<ChatMentionedOffer>>> GetMentionsAsync(
        IReadOnlyCollection<Guid> messageIds, CancellationToken cancellationToken = default)
    {
        if (messageIds.Count == 0) return new();

        var rows = await (from link in _db.ChatMessageOffers.AsNoTracking()
                          join offer in _db.Offers on link.OfferId equals offer.Id
                          join customer in _db.Customers on offer.CustomerId equals customer.Id
                          where messageIds.Contains(link.MessageId)
                          select new ChatMentionedOffer
                          {
                              MessageId = link.MessageId,
                              OfferId = offer.Id,
                              Reference = offer.Reference,
                              CustomerName = customer.Name
                          })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.MessageId)
            .ToDictionary(group => group.Key, group => group.ToList());
    }
}

internal sealed class RecordingChatNotifier : IChatNotifier
{
    public List<(Guid UserId, MessageDto Message, ConversationSummaryDto Conversation)> Messages { get; } = new();
    public List<(Guid PeerUserId, string Kind, long UpToSeq)> Receipts { get; } = new();
    public List<(Guid PeerUserId, Guid ConversationId, Guid UserId, bool IsTyping)> Typing { get; } = new();
    public List<(Guid UserId, bool Online)> Presence { get; } = new();
    public List<(Guid UserId, Guid AnnouncementId)> Announcements { get; } = new();
    public List<(Guid AdminUserId, Guid AnnouncementId, string Kind)> AnnouncementReceipts { get; } = new();

    public Task MessageCreatedAsync(
        IReadOnlyCollection<Guid> userIds, MessageDto message, ConversationSummaryDto conversation,
        CancellationToken cancellationToken = default)
    {
        foreach (var userId in userIds) Messages.Add((userId, message, conversation));
        return Task.CompletedTask;
    }

    public Task ReceiptAsync(
        Guid peerUserId, Guid conversationId, Guid userId, string kind, long upToSeq,
        DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        Receipts.Add((peerUserId, kind, upToSeq));
        return Task.CompletedTask;
    }

    public Task PresenceAsync(Guid userId, bool online, CancellationToken cancellationToken = default)
    {
        Presence.Add((userId, online));
        return Task.CompletedTask;
    }

    public Task TypingAsync(
        Guid peerUserId, Guid conversationId, Guid userId, bool isTyping,
        CancellationToken cancellationToken = default)
    {
        Typing.Add((peerUserId, conversationId, userId, isTyping));
        return Task.CompletedTask;
    }

    public Task AnnouncementCreatedAsync(
        IReadOnlyCollection<Guid> userIds, AnnouncementDto announcement,
        CancellationToken cancellationToken = default)
    {
        foreach (var userId in userIds) Announcements.Add((userId, announcement.Id));
        return Task.CompletedTask;
    }

    public Task AnnouncementReceiptAsync(
        Guid adminUserId, Guid announcementId, Guid userId, string kind, DateTimeOffset at,
        CancellationToken cancellationToken = default)
    {
        AnnouncementReceipts.Add((adminUserId, announcementId, kind));
        return Task.CompletedTask;
    }
}

/// <summary>In-memory file store: bytes are kept in a dictionary, so tests never touch the disk.</summary>
internal sealed class FakeChatFileStore : IChatFileStore
{
    public Dictionary<string, byte[]> Files { get; } = new();

    public string RootPath => "fake-root";

    public long AvailableFreeBytes { get; set; } = long.MaxValue;

    public long TotalDiskBytes { get; set; } = long.MaxValue;

    public Task SaveAsync(string key, Stream content, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        Files[key] = buffer.ToArray();
        return Task.CompletedTask;
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream?>(Files.TryGetValue(key, out var bytes)
            ? new MemoryStream(bytes)
            : null);

    public Task<long> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        long freed = 0;
        foreach (var candidate in new[] { key, key + ".thumb" })
        {
            if (Files.Remove(candidate, out var bytes)) freed += bytes.Length;
        }

        return Task.FromResult(freed);
    }

    public long GetSize(string key) => Files.TryGetValue(key, out var bytes) ? bytes.Length : 0;
}

/// <summary>A file store whose deletes fail once, to prove the purge job reports a failure.</summary>
internal sealed class FailingChatFileStore : IChatFileStore
{
    public Dictionary<string, byte[]> Files { get; } = new();
    public bool Failing { get; set; } = true;

    public string RootPath => "fake-root";
    public long AvailableFreeBytes => long.MaxValue;
    public long TotalDiskBytes => long.MaxValue;

    public Task SaveAsync(string key, Stream content, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        Files[key] = buffer.ToArray();
        return Task.CompletedTask;
    }

    public Task<Stream?> OpenReadAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream?>(Files.TryGetValue(key, out var bytes) ? new MemoryStream(bytes) : null);

    public Task<long> DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        if (Failing) throw new IOException("The file is locked.");
        return Task.FromResult(Files.Remove(key, out var bytes) ? (long)bytes.Length : 0L);
    }

    public long GetSize(string key) => Files.TryGetValue(key, out var bytes) ? bytes.Length : 0;
}

internal static class ChatTestFactory
{
    public static User AddUser(
        AppDbContext context, string fullName, bool active = true, UserRole role = UserRole.Sales)
    {
        var user = new User
        {
            Username = fullName.Replace(" ", "").ToLowerInvariant(),
            FullName = fullName,
            Initials = string.Concat(fullName.Split(' ').Select(p => p[0])).ToUpperInvariant(),
            PasswordHash = "x",
            Role = role,
            IsActive = active,
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow
        };
        context.Users.Add(user);
        context.SaveChanges();
        return user;
    }

    public static Offer AddOffer(AppDbContext context, string reference, string customerName)
    {
        var customer = new Customer
        {
            CustomerCode = $"C-{Guid.NewGuid().ToString("N")[..6]}",
            Name = customerName,
            Address = "Address",
            DefaultCurrency = "EGP"
        };
        context.Customers.Add(customer);
        var offer = new Offer
        {
            Reference = reference,
            CustomerId = customer.Id,
            RootOfferId = Guid.NewGuid(),
            IssueDate = DateOnly.FromDateTime(DateTime.UtcNow),
            DueDate = DateOnly.FromDateTime(DateTime.UtcNow)
        };
        context.Offers.Add(offer);
        context.SaveChanges();
        return offer;
    }

    public static (ChatService Service, InMemoryChatStore Store, ChatPresenceTracker Presence) Create(        AppDbContext context, IChatNotifier? notifier = null)
    {
        var store = new InMemoryChatStore(context);
        var presence = new ChatPresenceTracker(TimeSpan.FromMilliseconds(20));
        var service = new ChatService(
            new Repository<User>(context),
            new Repository<ChatConversation>(context),
            new Repository<ChatMessage>(context),
            new Repository<ChatAttachment>(context),
            new Repository<Offer>(context),
            store,
            presence,
            notifier);
        return (service, store, presence);
    }
}
