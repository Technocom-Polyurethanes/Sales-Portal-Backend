using Microsoft.EntityFrameworkCore;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Services;
using sales_portal.domain.Enums;
using sales_portal.domain.Models;
using Xunit;

namespace SalesPortal.Tests;

public class ChatServiceTests
{
    private static readonly Guid ClientId = Guid.NewGuid();

    private static SendMessageRequestDto Text(Guid recipient, string body = "hello") => new()
    {
        RecipientUserId = recipient,
        ClientMessageId = Guid.NewGuid(),
        Kind = "text",
        Body = body
    };

    [Fact]
    public async Task Send_creates_one_conversation_and_retry_returns_the_original()
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");

        var request = new SendMessageRequestDto
        {
            RecipientUserId = peer.Id,
            ClientMessageId = ClientId,
            Kind = "text",
            Body = " first "
        };

        var first = await service.SendMessageAsync(me.Id, request, default);
        var retry = await service.SendMessageAsync(me.Id, request, default);

        Assert.Equal("first", first.Message.Body);
        Assert.Equal(first.Message.Id, retry.Message.Id);
        Assert.Equal(first.Message.Seq, retry.Message.Seq);
        Assert.Single(db.Context.ChatConversations);
        Assert.Single(db.Context.ChatMessages);
        Assert.Equal(2, db.Context.ChatParticipants.Count());

        var fromPeer = await service.SendMessageAsync(
            peer.Id,
            new SendMessageRequestDto
            {
                ConversationId = first.Conversation.Id,
                ClientMessageId = Guid.NewGuid(),
                Kind = "text",
                Body = "reply"
            },
            default);
        Assert.Equal(2, fromPeer.Message.Seq);
    }

    [Fact]
    public async Task The_summary_sent_to_the_peer_is_from_the_peer_viewpoint()
    {
        using var db = new TestDatabase();
        var notifier = new RecordingChatNotifier();
        var (service, _, _) = ChatTestFactory.Create(db.Context, notifier);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");

        await service.SendMessageAsync(me.Id, Text(peer.Id, "one"), default);
        var second = await service.SendMessageAsync(me.Id, Text(peer.Id, "two"), default);
        await service.AckReadAsync(peer.Id, second.Conversation.Id, 2, default);

        notifier.Messages.Clear();
        await service.SendMessageAsync(me.Id, Text(peer.Id, "three"), default);

        var toPeer = notifier.Messages.Single(item => item.UserId == peer.Id).Conversation;
        Assert.Equal(1, toPeer.UnreadCount);
        Assert.Equal(2, toPeer.MyReadSeq);

        var toMe = notifier.Messages.Single(item => item.UserId == me.Id).Conversation;
        Assert.Equal(0, toMe.UnreadCount);
        Assert.Equal(2, toMe.PeerReadSeq);
    }

    [Fact]
    public async Task Offers_mentioned_are_saved_and_returned_in_history()
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");
        var first = ChatTestFactory.AddOffer(db.Context, "Loc/0001-2026/YL/JD", "Cairo Customer");
        var second = ChatTestFactory.AddOffer(db.Context, "Int/0002-2026/YL/JD", "Alexandria Customer");

        var sent = await service.SendMessageAsync(me.Id, new SendMessageRequestDto
        {
            RecipientUserId = peer.Id,
            ClientMessageId = Guid.NewGuid(),
            Kind = "text",
            Body = "See these offers",
            OfferIds = new List<Guid> { first.Id, second.Id }
        }, default);

        Assert.Equal(2, sent.Message.Offers.Count);
        Assert.Contains(sent.Message.Offers, offer => offer.Reference == first.Reference && offer.CustomerName == "Cairo Customer");

        var history = await service.GetMessagesAsync(
            peer.Id, sent.Conversation.Id, null, null, 30, default);
        var stored = Assert.Single(history.Items);
        Assert.Equal(2, stored.Offers.Count);
        Assert.Equal(
            new[] { first.Reference, second.Reference }.OrderBy(value => value),
            stored.Offers.Select(offer => offer.Reference).OrderBy(value => value));
    }

    [Fact]
    public async Task A_message_may_only_mention_offers_and_at_most_five()
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");
        var offer = ChatTestFactory.AddOffer(db.Context, "Loc/0003-2026/YL/JD", "Customer");

        var onlyOffer = await service.SendMessageAsync(me.Id, new SendMessageRequestDto
        {
            RecipientUserId = peer.Id,
            ClientMessageId = Guid.NewGuid(),
            Kind = "text",
            OfferIds = new List<Guid> { offer.Id }
        }, default);
        Assert.Null(onlyOffer.Message.Body);
        Assert.Single(onlyOffer.Message.Offers);

        var unknown = await Assert.ThrowsAsync<ChatException>(() => service.SendMessageAsync(
            me.Id,
            new SendMessageRequestDto
            {
                RecipientUserId = peer.Id,
                ClientMessageId = Guid.NewGuid(),
                Kind = "text",
                Body = "hi",
                OfferIds = new List<Guid> { Guid.NewGuid() }
            },
            default));
        Assert.Equal(404, unknown.StatusCode);
        Assert.Equal("chat.offer_not_found", unknown.Code);

        var tooMany = await Assert.ThrowsAsync<ChatException>(() => service.SendMessageAsync(
            me.Id,
            new SendMessageRequestDto
            {
                RecipientUserId = peer.Id,
                ClientMessageId = Guid.NewGuid(),
                Kind = "text",
                Body = "hi",
                OfferIds = Enumerable.Range(0, ChatService.MaxMentionedOffers + 1)
                    .Select(_ => Guid.NewGuid())
                    .ToList()
            },
            default));
        Assert.Equal("chat.too_many_offers", tooMany.Code);
    }

    [Fact]
    public async Task Retrying_a_send_returns_the_same_mentions()
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");
        var offer = ChatTestFactory.AddOffer(db.Context, "Loc/0004-2026/YL/JD", "Customer");

        var request = new SendMessageRequestDto
        {
            RecipientUserId = peer.Id,
            ClientMessageId = Guid.NewGuid(),
            Kind = "text",
            Body = "retry me",
            OfferIds = new List<Guid> { offer.Id }
        };

        var first = await service.SendMessageAsync(me.Id, request, default);
        var retry = await service.SendMessageAsync(me.Id, request, default);

        Assert.Equal(first.Message.Id, retry.Message.Id);
        Assert.Equal(offer.Id, Assert.Single(retry.Message.Offers).Id);
        Assert.Single(db.Context.ChatMessageOffers);
    }

    [Fact]
    public async Task Unread_counts_and_watermarks_never_go_backwards()
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");

        var sent = await service.SendMessageAsync(me.Id, Text(peer.Id, "one"), default);
        await service.SendMessageAsync(me.Id, Text(peer.Id, "two"), default);
        var conversationId = sent.Conversation.Id;

        var peerList = await service.ListConversationsAsync(peer.Id, null, default);
        Assert.Equal(2, peerList.Single().UnreadCount);

        await service.AckReadAsync(peer.Id, conversationId, 2, default);
        await service.AckReadAsync(peer.Id, conversationId, 1, default);

        peerList = await service.ListConversationsAsync(peer.Id, null, default);
        Assert.Equal(0, peerList.Single().UnreadCount);
        Assert.Equal(2, peerList.Single().MyReadSeq);

        var mine = await service.ListConversationsAsync(me.Id, null, default);
        Assert.Equal(2, mine.Single().PeerReadSeq);
        Assert.Equal(2, mine.Single().PeerDeliveredSeq);
    }

    [Fact]
    public async Task Receipts_are_per_message_and_only_shown_to_the_sender()
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");

        var sent = await service.SendMessageAsync(me.Id, Text(peer.Id), default);
        var conversationId = sent.Conversation.Id;

        await service.AckDeliveredAsync(peer.Id, conversationId, 1, default);
        var mine = await service.GetMessagesAsync(me.Id, conversationId, null, null, 30, default);
        Assert.NotNull(mine.Items.Single().DeliveredAt);
        Assert.Null(mine.Items.Single().ReadAt);

        await service.AckReadAsync(peer.Id, conversationId, 1, default);
        mine = await service.GetMessagesAsync(me.Id, conversationId, null, null, 30, default);
        Assert.NotNull(mine.Items.Single().ReadAt);

        var theirs = await service.GetMessagesAsync(peer.Id, conversationId, null, null, 30, default);
        Assert.Null(theirs.Items.Single().DeliveredAt);
        Assert.Null(theirs.Items.Single().ReadAt);
    }

    [Fact]
    public async Task Messages_page_before_and_after()
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");

        var first = await service.SendMessageAsync(me.Id, Text(peer.Id, "m1"), default);
        for (var index = 2; index <= 5; index++)
        {
            await service.SendMessageAsync(me.Id, Text(peer.Id, $"m{index}"), default);
        }

        var conversationId = first.Conversation.Id;

        var latest = await service.GetMessagesAsync(me.Id, conversationId, null, null, 2, default);
        Assert.Equal(new long[] { 4, 5 }, latest.Items.Select(m => m.Seq));
        Assert.True(latest.HasMore);

        var older = await service.GetMessagesAsync(me.Id, conversationId, before: 4, after: null, 2, default);
        Assert.Equal(new long[] { 2, 3 }, older.Items.Select(m => m.Seq));
        Assert.True(older.HasMore);

        var gap = await service.GetMessagesAsync(me.Id, conversationId, before: null, after: 3, 5, default);
        Assert.Equal(new long[] { 4, 5 }, gap.Items.Select(m => m.Seq));
        Assert.False(gap.HasMore);
    }

    [Fact]
    public async Task Non_participant_and_admin_get_404()
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");
        var admin = ChatTestFactory.AddUser(db.Context, "Admin User", role: UserRole.Admin);

        var sent = await service.SendMessageAsync(me.Id, Text(peer.Id), default);
        var conversationId = sent.Conversation.Id;

        var read = await Assert.ThrowsAsync<ChatException>(
            () => service.GetMessagesAsync(admin.Id, conversationId, null, null, 30, default));
        Assert.Equal(404, read.StatusCode);
        Assert.Equal("chat.conversation_not_found", read.Code);

        var write = await Assert.ThrowsAsync<ChatException>(
            () => service.SendMessageAsync(admin.Id, new SendMessageRequestDto
            {
                ConversationId = conversationId,
                ClientMessageId = Guid.NewGuid(),
                Kind = "text",
                Body = "peek"
            }, default));
        Assert.Equal(404, write.StatusCode);
    }

    public static IEnumerable<object[]> InvalidSends()
    {
        yield return new object[] { "empty", "chat.empty_message" };
        yield return new object[] { "long", "chat.message_too_long" };
        yield return new object[] { "self", "chat.cannot_message_self" };
        yield return new object[] { "inactive", "chat.recipient_inactive" };
        yield return new object[] { "unknown", "chat.recipient_not_found" };
        yield return new object[] { "both", "chat.conversation_not_found" };
        yield return new object[] { "image-without-attachment", "chat.attachment_invalid" };
        yield return new object[] { "unknown-attachment", "chat.attachment_not_found" };
        yield return new object[] { "unknown-kind", "chat.unknown" };
        yield return new object[] { "empty-client-id", "chat.unknown" };
    }

    [Theory]
    [MemberData(nameof(InvalidSends))]
    public async Task Send_validation_matrix(string scenario, string expectedCode)
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");
        var inactive = ChatTestFactory.AddUser(db.Context, "Inactive User", active: false);

        var request = new SendMessageRequestDto
        {
            RecipientUserId = peer.Id,
            ClientMessageId = Guid.NewGuid(),
            Kind = "text",
            Body = "hello"
        };

        switch (scenario)
        {
            case "empty":
                request.Body = "   ";
                break;
            case "long":
                request.Body = new string('x', ChatService.MaxBodyLength + 1);
                break;
            case "self":
                request.RecipientUserId = me.Id;
                break;
            case "inactive":
                request.RecipientUserId = inactive.Id;
                break;
            case "unknown":
                request.RecipientUserId = Guid.NewGuid();
                break;
            case "both":
                request.ConversationId = Guid.NewGuid();
                break;
            case "image-without-attachment":
                request.Kind = "image";
                break;
            case "unknown-attachment":
                request.AttachmentId = Guid.NewGuid();
                break;
            case "unknown-kind":
                request.Kind = "voice";
                break;
            case "empty-client-id":
                request.ClientMessageId = Guid.Empty;
                break;
        }

        var exception = await Assert.ThrowsAsync<ChatException>(
            () => service.SendMessageAsync(me.Id, request, default));
        Assert.Equal(expectedCode, exception.Code);
    }

    [Fact]
    public async Task Search_needs_two_characters_and_hides_inactive_and_self()
    {
        using var db = new TestDatabase();
        var (service, _, _) = ChatTestFactory.Create(db.Context);
        var me = ChatTestFactory.AddUser(db.Context, "Alice Me");
        ChatTestFactory.AddUser(db.Context, "Alice Peer");
        ChatTestFactory.AddUser(db.Context, "Alice Inactive", active: false);
        ChatTestFactory.AddUser(db.Context, "Bob Other");

        Assert.Empty(await service.SearchUsersAsync(me.Id, "a", 20, default));

        var results = await service.SearchUsersAsync(me.Id, "alice", 20, default);
        Assert.Single(results);
        Assert.Equal("Alice Peer", results[0].FullName);
        Assert.False(results[0].Online);
    }

    [Fact]
    public async Task Typing_reaches_the_peer_only_for_participants()
    {
        using var db = new TestDatabase();
        var notifier = new RecordingChatNotifier();
        var (service, _, _) = ChatTestFactory.Create(db.Context, notifier);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");
        var admin = ChatTestFactory.AddUser(db.Context, "Admin User", role: UserRole.Admin);

        var sent = await service.SendMessageAsync(me.Id, Text(peer.Id), default);
        var conversationId = sent.Conversation.Id;

        await service.SetTypingAsync(me.Id, conversationId, true, default);
        var typing = Assert.Single(notifier.Typing);
        Assert.Equal(peer.Id, typing.PeerUserId);
        Assert.True(typing.IsTyping);

        await service.SetTypingAsync(admin.Id, conversationId, true, default);
        Assert.Single(notifier.Typing);
    }

    [Fact]
    public async Task Send_and_receipts_notify_both_sides()
    {
        using var db = new TestDatabase();
        var notifier = new RecordingChatNotifier();
        var (service, _, _) = ChatTestFactory.Create(db.Context, notifier);
        var me = ChatTestFactory.AddUser(db.Context, "Me User");
        var peer = ChatTestFactory.AddUser(db.Context, "Peer User");

        var sent = await service.SendMessageAsync(me.Id, Text(peer.Id), default);
        Assert.Equal(2, notifier.Messages.Count);
        Assert.Contains(notifier.Messages, item => item.UserId == peer.Id);
        Assert.Contains(notifier.Messages, item => item.UserId == me.Id);
        await service.AckDeliveredAsync(peer.Id, sent.Conversation.Id, 1, default);
        var receipt = Assert.Single(notifier.Receipts);
        Assert.Equal(me.Id, receipt.PeerUserId);
        Assert.Equal("delivered", receipt.Kind);
        Assert.Equal(1, receipt.UpToSeq);

        await service.AckReadAsync(peer.Id, sent.Conversation.Id, 1, default);
        Assert.Equal("read", notifier.Receipts.Last().Kind);
    }

    [Fact]
    public async Task Presence_count_connections_and_grace()
    {
        var presence = new sales_portal.core.Chat.ChatPresenceTracker(TimeSpan.FromMilliseconds(50));
        var userId = Guid.NewGuid();
        var events = new List<bool>();
        presence.PresenceChanged += (_, online) => events.Add(online);

        presence.Connected(userId);
        presence.Connected(userId);
        Assert.True(presence.IsOnline(userId));

        presence.Disconnected(userId);
        Assert.True(presence.IsOnline(userId));

        presence.Disconnected(userId);
        Assert.True(presence.IsOnline(userId));

        await Task.Delay(400);
        Assert.False(presence.IsOnline(userId));
        Assert.Equal(new[] { true, false }, events);
    }

    [Fact]
    public async Task Reconnect_within_grace_stays_online()
    {
        var presence = new sales_portal.core.Chat.ChatPresenceTracker(TimeSpan.FromMilliseconds(300));
        var userId = Guid.NewGuid();
        var events = new List<bool>();
        presence.PresenceChanged += (_, online) => events.Add(online);

        presence.Connected(userId);
        presence.Disconnected(userId);
        presence.Connected(userId);

        await Task.Delay(500);
        Assert.True(presence.IsOnline(userId));
        Assert.Equal(new[] { true }, events);
    }
}
