using Microsoft.EntityFrameworkCore;
using sales_portal.core.Exceptions;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Chat;
using sales_portal.infrastructure.Contexts;
using Xunit;

namespace SalesPortal.Tests;

/// <summary>
/// Real-Postgres proof for the concurrency-sensitive chat store. Skipped when the test
/// connection string is not configured (the same convention as PortalNotificationIntegrationTests).
/// </summary>
[Collection(ProcessEnvironment.Name)]
public class ChatStorePostgresTests
{
    private const string TestConnectionStringEnv = "SALES_PORTAL_TEST_DB_CONNECTION_STRING";

    private static string? ConnectionString() =>
        Environment.GetEnvironmentVariable(TestConnectionStringEnv);

    private static AppDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsAssembly("sales_portal.infrastructure"))
            .UseSnakeCaseNamingConvention()
            .Options);

    private static async Task<AppDbContext> PrepareAsync()
    {
        var context = CreateContext(ConnectionString()!);
        await context.Database.MigrateAsync();
        return context;
    }

    private static ChatMessage Message(Guid conversationId, Guid senderId, Guid clientMessageId) => new()
    {
        ConversationId = conversationId,
        SenderId = senderId,
        ClientMessageId = clientMessageId,
        Kind = sales_portal.domain.Enums.ChatMessageKind.Text,
        Body = "hello"
    };

    [Fact]
    public async Task Concurrent_first_messages_create_one_conversation()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString())) return;

        await using var first = await PrepareAsync();
        await using var second = CreateContext(ConnectionString()!);
        var storeA = new PostgresChatStore(first);
        var storeB = new PostgresChatStore(second);
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;

        var results = await Task.WhenAll(
            storeA.GetOrCreateDirectConversationAsync(a, b, now),
            storeB.GetOrCreateDirectConversationAsync(b, a, now));

        Assert.Equal(results[0].Id, results[1].Id);
        Assert.Equal(1, await first.ChatConversations.CountAsync(
            c => c.DirectKey == (a.CompareTo(b) <= 0 ? $"{a}:{b}" : $"{b}:{a}")));
        Assert.Equal(2, await first.ChatParticipants.CountAsync(
            p => p.ConversationId == results[0].Id));
    }

    [Fact]
    public async Task Concurrent_sends_get_unique_ordered_sequences()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString())) return;

        await using var setup = await PrepareAsync();
        var store = new PostgresChatStore(setup);
        var user = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var conversation = await store.GetOrCreateDirectConversationAsync(
            user, peer, DateTimeOffset.UtcNow);

        var contexts = Enumerable.Range(0, 8)
            .Select(_ => CreateContext(ConnectionString()!))
            .ToList();
        try
        {
            var sends = contexts.Select(context =>
            {
                var sender = new PostgresChatStore(context);
                return Task.Run(() => sender.AppendMessageAsync(
                    Message(conversation.Id, user, Guid.NewGuid()), null, [], DateTimeOffset.UtcNow));
            }).ToList();

            var results = await Task.WhenAll(sends);
            var seqs = results.Select(c => c.LastSeq).OrderBy(seq => seq).ToArray();
            Assert.Equal(Enumerable.Range(1, 8).Select(i => (long)i), seqs);
            Assert.Equal(8, await setup.ChatMessages.CountAsync(m => m.ConversationId == conversation.Id));
        }
        finally
        {
            foreach (var context in contexts) await context.DisposeAsync();
        }
    }

    [Fact]
    public async Task Duplicate_client_message_rolls_back_and_keeps_the_original_seq()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString())) return;

        await using var context = await PrepareAsync();
        var store = new PostgresChatStore(context);
        var user = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var conversation = await store.GetOrCreateDirectConversationAsync(
            user, peer, DateTimeOffset.UtcNow);
        var clientId = Guid.NewGuid();

        await store.AppendMessageAsync(
            Message(conversation.Id, user, clientId), null, [], DateTimeOffset.UtcNow);

        await Assert.ThrowsAsync<DuplicateChatMessageException>(() => store.AppendMessageAsync(
            Message(conversation.Id, user, clientId), null, [], DateTimeOffset.UtcNow));

        var stored = await context.ChatConversations.AsNoTracking()
            .SingleAsync(c => c.Id == conversation.Id);
        Assert.Equal(1, stored.LastSeq);
        Assert.Equal(1, await context.ChatMessages.CountAsync(m => m.ConversationId == conversation.Id));
    }

    [Fact]
    public async Task Watermarks_only_move_forward_and_read_fills_delivered()
    {
        if (string.IsNullOrWhiteSpace(ConnectionString())) return;

        await using var context = await PrepareAsync();
        var store = new PostgresChatStore(context);
        var user = Guid.NewGuid();
        var peer = Guid.NewGuid();
        var conversation = await store.GetOrCreateDirectConversationAsync(
            user, peer, DateTimeOffset.UtcNow);

        await store.AppendMessageAsync(
            Message(conversation.Id, user, Guid.NewGuid()), null, [], DateTimeOffset.UtcNow);
        await store.AppendMessageAsync(
            Message(conversation.Id, user, Guid.NewGuid()), null, [], DateTimeOffset.UtcNow);

        var now = DateTimeOffset.UtcNow;
        await store.MarkReadAsync(conversation.Id, peer, 2, now);
        await store.MarkReadAsync(conversation.Id, peer, 1, now);

        var participant = await context.ChatParticipants.AsNoTracking()
            .SingleAsync(p => p.ConversationId == conversation.Id && p.UserId == peer);
        Assert.Equal(2, participant.LastReadSeq);
        Assert.Equal(2, participant.LastDeliveredSeq);

        var messages = await context.ChatMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversation.Id)
            .ToListAsync();
        Assert.All(messages, message =>
        {
            Assert.NotNull(message.DeliveredAt);
            Assert.NotNull(message.ReadAt);
        });
    }
}
