using Microsoft.EntityFrameworkCore;
using sales_portal.core.Chat;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.IService;
using sales_portal.domain.Enums;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;

namespace sales_portal.core.Services;

/// <summary>
/// The 1:1 chat rules: who may see a thread, what a message may contain, paging and receipts.
/// Concurrency (sequence numbers, watermarks) is delegated to <see cref="IChatStore"/>.
/// </summary>
public class ChatService : IChatService
{
    public const int MaxBodyLength = 4000;
    public const int MaxMentionedOffers = 5;
    public const int DefaultPageSize = 30;
    public const int MaxPageSize = 100;

    private readonly IRepository<User> _users;
    private readonly IRepository<ChatConversation> _conversations;
    private readonly IRepository<ChatMessage> _messages;
    private readonly IRepository<ChatAttachment> _attachments;
    private readonly IRepository<Offer> _offers;
    private readonly IChatStore _store;
    private readonly IChatPresenceTracker _presence;
    private readonly IChatNotifier _notifier;

    public ChatService(
        IRepository<User> users,
        IRepository<ChatConversation> conversations,
        IRepository<ChatMessage> messages,
        IRepository<ChatAttachment> attachments,
        IRepository<Offer> offers,
        IChatStore store,
        IChatPresenceTracker presence,
        IChatNotifier? notifier = null)
    {
        _users = users;
        _conversations = conversations;
        _messages = messages;
        _attachments = attachments;
        _offers = offers;
        _store = store;
        _presence = presence;
        _notifier = notifier ?? NoChatNotifier.Instance;
    }

    public async Task<List<ChatUserSearchResultDto>> SearchUsersAsync(
        Guid me, string? query, int limit, CancellationToken cancellationToken)
    {
        var term = query?.Trim().ToLowerInvariant() ?? string.Empty;
        if (term.Length < 2) return new List<ChatUserSearchResultDto>();

        limit = Math.Clamp(limit, 1, 50);
        var users = await _users.GetAll().AsNoTracking()
            .Where(user => user.IsActive && user.Id != me &&
                (user.FullName.ToLower().Contains(term) || user.Username.ToLower().Contains(term)))
            .OrderBy(user => user.FullName)
            .Take(limit)
            .ToListAsync(cancellationToken);

        return users.Select(user => new ChatUserSearchResultDto
        {
            Id = user.Id,
            FullName = user.FullName,
            Role = user.Role.ToString(),
            Initials = user.Initials,
            Online = _presence.IsOnline(user.Id)
        }).ToList();
    }

    public async Task<List<ConversationSummaryDto>> ListConversationsAsync(
        Guid me, DateTimeOffset? updatedSince, CancellationToken cancellationToken)
    {
        var ids = await _store.GetConversationIdsForUserAsync(me, cancellationToken);
        if (ids.Count == 0) return new List<ConversationSummaryDto>();

        var query = _conversations.GetAll().AsNoTracking().Where(c => ids.Contains(c.Id));
        if (updatedSince is { } since)
        {
            query = query.Where(c => c.LastMessageAt > since || c.UpdatedAt > since);
        }

        var conversations = await query
            .OrderByDescending(c => c.LastMessageAt)
            .ToListAsync(cancellationToken);

        return await BuildSummariesAsync(conversations, me, cancellationToken);
    }

    public async Task<MessagesPageDto> GetMessagesAsync(
        Guid me, Guid conversationId, long? before, long? after, int limit,
        CancellationToken cancellationToken)
    {
        await RequireParticipantAsync(conversationId, me, cancellationToken);
        limit = Math.Clamp(limit, 1, MaxPageSize);

        var query = _messages.GetAll().AsNoTracking()
            .Where(message => message.ConversationId == conversationId);

        List<ChatMessage> page;
        bool hasMore;

        if (after is { } afterSeq)
        {
            page = await query.Where(message => message.Seq > afterSeq)
                .OrderBy(message => message.Seq)
                .Take(limit + 1)
                .ToListAsync(cancellationToken);
            hasMore = page.Count > limit;
            if (hasMore) page.RemoveAt(page.Count - 1);
        }
        else if (before is { } beforeSeq)
        {
            page = await query.Where(message => message.Seq < beforeSeq)
                .OrderByDescending(message => message.Seq)
                .Take(limit + 1)
                .ToListAsync(cancellationToken);
            hasMore = page.Count > limit;
            if (hasMore) page.RemoveAt(page.Count - 1);
            page.Reverse();
        }
        else
        {
            page = await query.OrderByDescending(message => message.Seq)
                .Take(limit + 1)
                .ToListAsync(cancellationToken);
            hasMore = page.Count > limit;
            if (hasMore) page.RemoveAt(page.Count - 1);
            page.Reverse();
        }

        var attachments = await LoadAttachmentsAsync(page, cancellationToken);
        var mentions = await LoadMentionsAsync(page.Select(message => message.Id), cancellationToken);
        return new MessagesPageDto
        {
            Items = page.Select(message => MapMessage(message, me, attachments, mentions)).ToList(),
            HasMore = hasMore
        };
    }

    public async Task<SendMessageResponseDto> SendMessageAsync(
        Guid me, SendMessageRequestDto request, CancellationToken cancellationToken)
    {
        var kind = ParseKind(request.Kind);
        var body = request.Body?.Trim();
        var offerIds = (request.OfferIds ?? [])
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
        if (offerIds.Count > MaxMentionedOffers)
        {
            throw new ChatException(400, "chat.too_many_offers",
                $"A message may mention at most {MaxMentionedOffers} offers.");
        }

        if (body is { Length: > MaxBodyLength })
        {
            throw new ChatException(400, "chat.message_too_long",
                $"A message may be at most {MaxBodyLength} characters.");
        }

        if (request.AttachmentId is null && offerIds.Count == 0 && string.IsNullOrEmpty(body))
        {
            throw new ChatException(400, "chat.empty_message", "The message is empty.");
        }

        if (request.ClientMessageId == Guid.Empty)
        {
            throw new ChatException(400, "chat.unknown", "clientMessageId is required.");
        }

        if (request.ConversationId.HasValue == request.RecipientUserId.HasValue)
        {
            throw new ChatException(400, "chat.conversation_not_found",
                "Provide exactly one of conversationId or recipientUserId.");
        }

        ChatConversation? conversation = null;
        Guid peerId;

        if (request.ConversationId is { } conversationId)
        {
            (conversation, peerId) = await RequireConversationAsync(me, conversationId, cancellationToken);
            var peerActive = await _users.GetAll().AsNoTracking()
                .AnyAsync(user => user.Id == peerId && user.IsActive, cancellationToken);
            if (!peerActive)
            {
                throw new ChatException(400, "chat.recipient_inactive", "The recipient is not active.");
            }
        }
        else
        {
            var recipientId = request.RecipientUserId!.Value;
            if (recipientId == me)
            {
                throw new ChatException(400, "chat.cannot_message_self", "You cannot message yourself.");
            }

            var recipient = await _users.GetAll().AsNoTracking()
                .FirstOrDefaultAsync(user => user.Id == recipientId, cancellationToken)
                ?? throw new ChatException(404, "chat.recipient_not_found", "The recipient was not found.");

            if (!recipient.IsActive)
            {
                throw new ChatException(400, "chat.recipient_inactive", "The recipient is not active.");
            }

            peerId = recipientId;
        }

        // A retry of the same send returns the original message instead of a duplicate.
        var existing = await _messages.GetAll().AsNoTracking()
            .FirstOrDefaultAsync(message =>
                message.SenderId == me && message.ClientMessageId == request.ClientMessageId,
                cancellationToken);
        if (existing is not null)
        {
            return await BuildSendResponseAsync(existing, me, cancellationToken);
        }

        ChatAttachment? attachment = null;
        if (request.AttachmentId is { } attachmentId)
        {
            attachment = await _attachments.GetAll().AsNoTracking()
                .FirstOrDefaultAsync(item => item.Id == attachmentId, cancellationToken);

            if (attachment is null || attachment.UploaderId != me ||
                attachment.PurgedAt is not null || attachment.Scope != ChatAttachmentScope.Chat)
            {
                throw new ChatException(404, "chat.attachment_not_found", "The attachment was not found.");
            }

            if (attachment.Status == ChatAttachmentStatus.Attached)
            {
                throw new ChatException(400, "chat.attachment_invalid",
                    "The attachment is already part of a message.");
            }
        }

        if (kind != ChatMessageKind.Text && attachment is null)
        {
            throw new ChatException(400, "chat.attachment_invalid",
                "An image or document message needs an attachment.");
        }

        if (offerIds.Count > 0)
        {
            var found = await _offers.GetAll().AsNoTracking()
                .CountAsync(offer => offerIds.Contains(offer.Id), cancellationToken);
            if (found != offerIds.Count)
            {
                throw new ChatException(404, "chat.offer_not_found", "One of the offers was not found.");
            }
        }

        // Only now, with every check passed, is the conversation created: an empty thread must
        // never appear in either user's list because a send was rejected.
        if (conversation is null)
        {
            conversation = await _store.GetOrCreateDirectConversationAsync(
                me, peerId, DateTimeOffset.UtcNow, cancellationToken);
        }

        var message = new ChatMessage
        {
            ConversationId = conversation.Id,
            SenderId = me,
            ClientMessageId = request.ClientMessageId,
            Kind = kind,
            Body = string.IsNullOrEmpty(body) ? null : body,
            AttachmentId = attachment?.Id
        };

        try
        {
            conversation = await _store.AppendMessageAsync(
                message, attachment?.Id, offerIds, DateTimeOffset.UtcNow, cancellationToken);
        }
        catch (DuplicateChatMessageException)
        {
            _messages.ClearTracking();
            var original = await _messages.GetAll().AsNoTracking()
                .FirstAsync(item =>
                    item.SenderId == me && item.ClientMessageId == request.ClientMessageId,
                    cancellationToken);
            return await BuildSendResponseAsync(original, me, cancellationToken);
        }
        catch (AttachmentAlreadyUsedException)
        {
            throw new ChatException(400, "chat.attachment_invalid",
                "The attachment is already part of a message.");
        }

        var attachmentMap = attachment is null
            ? new Dictionary<Guid, ChatAttachment>()
            : new Dictionary<Guid, ChatAttachment> { [attachment.Id] = attachment };
        var mentions = await LoadMentionsAsync(new[] { message.Id }, cancellationToken);
        var messageDto = MapMessage(message, me, attachmentMap, mentions);

        // One summary per recipient: unread and watermark fields are relative to the viewer.
        var mine = (await BuildSummariesAsync(
            new List<ChatConversation> { conversation }, me, cancellationToken)).First();
        var theirs = (await BuildSummariesAsync(
            new List<ChatConversation> { conversation }, peerId, cancellationToken)).First();

        await _notifier.MessageCreatedAsync(new[] { me }, messageDto, mine, cancellationToken);
        await _notifier.MessageCreatedAsync(new[] { peerId }, messageDto, theirs, cancellationToken);

        return new SendMessageResponseDto { Message = messageDto, Conversation = mine };
    }

    public async Task AckDeliveredAsync(
        Guid me, Guid conversationId, long seq, CancellationToken cancellationToken)
    {
        var (conversation, peerId) = await RequireConversationAsync(me, conversationId, cancellationToken);
        var upToSeq = Math.Clamp(seq, 0, conversation.LastSeq);
        if (upToSeq == 0) return;

        var now = DateTimeOffset.UtcNow;
        await _store.MarkDeliveredAsync(conversationId, me, upToSeq, now, cancellationToken);
        await _notifier.ReceiptAsync(peerId, conversationId, me, "delivered", upToSeq, now, cancellationToken);
    }

    public async Task AckReadAsync(
        Guid me, Guid conversationId, long seq, CancellationToken cancellationToken)
    {
        var (conversation, peerId) = await RequireConversationAsync(me, conversationId, cancellationToken);
        var upToSeq = Math.Clamp(seq, 0, conversation.LastSeq);
        if (upToSeq == 0) return;

        var now = DateTimeOffset.UtcNow;
        await _store.MarkReadAsync(conversationId, me, upToSeq, now, cancellationToken);
        await _notifier.ReceiptAsync(peerId, conversationId, me, "read", upToSeq, now, cancellationToken);
    }

    public async Task SetTypingAsync(
        Guid me, Guid conversationId, bool isTyping, CancellationToken cancellationToken)
    {
        var participant = await _store.FindParticipantAsync(conversationId, me, cancellationToken);
        if (participant is null) return;

        var participants = await _store.GetParticipantsAsync(
            new[] { conversationId }, cancellationToken);
        var peer = participants.FirstOrDefault(item => item.UserId != me);
        if (peer is null) return;

        await _notifier.TypingAsync(peer.UserId, conversationId, me, isTyping, cancellationToken);
    }

    public Task<PresenceDto> GetPresenceAsync(CancellationToken cancellationToken) =>
        Task.FromResult(new PresenceDto
        {
            OnlineUserIds = _presence.OnlineUserIds.ToList()
        });

    // ------------------------------------------------------------------ helpers

    private async Task RequireParticipantAsync(
        Guid conversationId, Guid me, CancellationToken cancellationToken)
    {
        var participant = await _store.FindParticipantAsync(conversationId, me, cancellationToken);
        if (participant is null) throw ConversationNotFound();
    }

    private async Task<(ChatConversation Conversation, Guid PeerId)> RequireConversationAsync(
        Guid me, Guid conversationId, CancellationToken cancellationToken)
    {
        await RequireParticipantAsync(conversationId, me, cancellationToken);

        var conversation = await _conversations.GetAll().AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == conversationId, cancellationToken)
            ?? throw ConversationNotFound();

        var participants = await _store.GetParticipantsAsync(
            new[] { conversationId }, cancellationToken);
        var peer = participants.FirstOrDefault(item => item.UserId != me)
            ?? throw ConversationNotFound();

        return (conversation, peer.UserId);
    }

    private async Task<SendMessageResponseDto> BuildSendResponseAsync(
        ChatMessage message, Guid me, CancellationToken cancellationToken)
    {
        var conversation = await _conversations.GetAll().AsNoTracking()
            .FirstAsync(item => item.Id == message.ConversationId, cancellationToken);
        var summary = (await BuildSummariesAsync(
            new List<ChatConversation> { conversation }, me, cancellationToken)).First();
        var attachments = await LoadAttachmentsAsync(
            new[] { message }, cancellationToken);
        var mentions = await LoadMentionsAsync(new[] { message.Id }, cancellationToken);

        return new SendMessageResponseDto
        {
            Message = MapMessage(message, me, attachments, mentions),
            Conversation = summary
        };
    }

    private async Task<List<ConversationSummaryDto>> BuildSummariesAsync(
        List<ChatConversation> conversations, Guid me, CancellationToken cancellationToken)
    {
        if (conversations.Count == 0) return new List<ConversationSummaryDto>();

        var ids = conversations.Select(item => item.Id).ToList();
        var participants = await _store.GetParticipantsAsync(ids, cancellationToken);

        var peerIds = participants
            .Where(item => item.UserId != me)
            .Select(item => item.UserId)
            .Distinct()
            .ToList();
        var peers = await _users.GetAll().AsNoTracking()
            .Where(user => peerIds.Contains(user.Id))
            .ToDictionaryAsync(user => user.Id, cancellationToken);

        var lastSeqs = conversations.Select(item => item.LastSeq).ToList();
        var lastMessages = await _messages.GetAll().AsNoTracking()
            .Where(message => ids.Contains(message.ConversationId) && lastSeqs.Contains(message.Seq))
            .ToListAsync(cancellationToken);
        var lastByConversation = lastMessages
            .GroupBy(message => message.ConversationId)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(m => m.Seq).First());

        var result = new List<ConversationSummaryDto>();
        foreach (var conversation in conversations)
        {
            var members = participants.Where(item => item.ConversationId == conversation.Id).ToList();
            var mine = members.FirstOrDefault(item => item.UserId == me);
            var peer = members.FirstOrDefault(item => item.UserId != me);
            if (mine is null || peer is null) continue;

            peers.TryGetValue(peer.UserId, out var peerUser);
            lastByConversation.TryGetValue(conversation.Id, out var last);

            result.Add(new ConversationSummaryDto
            {
                Id = conversation.Id,
                Peer = peerUser is null
                    ? new ChatPeerDto { Id = peer.UserId }
                    : new ChatPeerDto
                    {
                        Id = peerUser.Id,
                        FullName = peerUser.FullName,
                        Role = peerUser.Role.ToString(),
                        Initials = peerUser.Initials
                    },
                LastSeq = conversation.LastSeq,
                LastMessage = last is null
                    ? null
                    : new LastMessageDto
                    {
                        Seq = last.Seq,
                        Kind = KindName(last.Kind),
                        Preview = Preview(last),
                        SenderId = last.SenderId,
                        CreatedAt = last.CreatedAt
                    },
                UnreadCount = Math.Max(0, conversation.LastSeq - mine.LastReadSeq),
                MyReadSeq = mine.LastReadSeq,
                PeerDeliveredSeq = peer.LastDeliveredSeq,
                PeerReadSeq = peer.LastReadSeq,
                LastMessageAt = conversation.LastMessageAt
            });
        }

        return result;
    }

    private async Task<Dictionary<Guid, ChatAttachment>> LoadAttachmentsAsync(
        IEnumerable<ChatMessage> messages, CancellationToken cancellationToken)
    {
        var ids = messages
            .Where(message => message.AttachmentId is not null)
            .Select(message => message.AttachmentId!.Value)
            .Distinct()
            .ToList();
        if (ids.Count == 0) return new Dictionary<Guid, ChatAttachment>();

        return await _attachments.GetAll().AsNoTracking()
            .Where(attachment => ids.Contains(attachment.Id))
            .ToDictionaryAsync(attachment => attachment.Id, cancellationToken);
    }

    private async Task<Dictionary<Guid, List<ChatMessageOfferDto>>> LoadMentionsAsync(
        IEnumerable<Guid> messageIds, CancellationToken cancellationToken)
    {
        var mentions = await _store.GetMentionsAsync(messageIds.ToList(), cancellationToken);
        return mentions.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Select(offer => new ChatMessageOfferDto
            {
                Id = offer.OfferId,
                Reference = offer.Reference,
                CustomerName = offer.CustomerName
            }).ToList());
    }

    private static MessageDto MapMessage(
        ChatMessage message,
        Guid me,
        IReadOnlyDictionary<Guid, ChatAttachment> attachments,
        IReadOnlyDictionary<Guid, List<ChatMessageOfferDto>> mentions)
    {
        ChatAttachmentDto? attachmentDto = null;
        if (message.AttachmentId is { } attachmentId && attachments.TryGetValue(attachmentId, out var attachment))
        {
            attachmentDto = MapAttachment(attachment);
        }

        var mine = message.SenderId == me;
        return new MessageDto
        {
            Id = message.Id,
            ConversationId = message.ConversationId,
            Seq = message.Seq,
            SenderId = message.SenderId,
            ClientMessageId = message.ClientMessageId,
            Kind = KindName(message.Kind),
            Body = message.Body,
            Attachment = attachmentDto,
            Offers = mentions.TryGetValue(message.Id, out var offerList)
                ? offerList
                : new List<ChatMessageOfferDto>(),
            CreatedAt = message.CreatedAt,
            DeliveredAt = mine ? message.DeliveredAt : null,
            ReadAt = mine ? message.ReadAt : null
        };
    }

    public static ChatAttachmentDto MapAttachment(ChatAttachment attachment) => new()
    {
        Id = attachment.Id,
        FileName = attachment.FileName,
        ContentType = attachment.ContentType,
        SizeBytes = attachment.SizeBytes,
        Kind = attachment.Kind.ToString().ToLowerInvariant(),
        Width = attachment.Width,
        Height = attachment.Height,
        HasThumbnail = attachment.HasThumbnail,
        Purged = attachment.PurgedAt is not null
    };

    private static string KindName(ChatMessageKind kind) => kind.ToString().ToLowerInvariant();

    private static string Preview(ChatMessage message)
    {
        if (message.Kind != ChatMessageKind.Text) return string.Empty;
        var body = message.Body ?? string.Empty;
        return body.Length <= 120 ? body : body[..120];
    }

    private static ChatMessageKind ParseKind(string? kind) =>
        Enum.TryParse<ChatMessageKind>(kind, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed)
            ? parsed
            : throw new ChatException(400, "chat.unknown", "Unknown message kind.");

    private static ChatException ConversationNotFound() =>
        new(404, "chat.conversation_not_found", "The conversation was not found.");
}
