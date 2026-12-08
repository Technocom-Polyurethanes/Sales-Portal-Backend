using Microsoft.EntityFrameworkCore;
using Npgsql;
using sales_portal.core.Exceptions;
using sales_portal.domain.Interfaces;
using sales_portal.domain.Models;
using sales_portal.infrastructure.Contexts;

namespace sales_portal.infrastructure.Chat;

/// <summary>
/// Chat persistence on Postgres. Sequence assignment is one UPDATE ... RETURNING under the
/// conversation row lock, so concurrent senders always get distinct, ordered seqs. Receipts are
/// single range updates. Everything else is plain EF.
/// </summary>
public sealed class PostgresChatStore : IChatStore
{
    private readonly AppDbContext _db;

    public PostgresChatStore(AppDbContext db) => _db = db;

    public async Task<ChatConversation> GetOrCreateDirectConversationAsync(
        Guid userA, Guid userB, DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        var (first, second) = userA.CompareTo(userB) <= 0 ? (userA, userB) : (userB, userA);
        var directKey = $"{first}:{second}";
        var id = Guid.NewGuid();

        // ON CONFLICT makes the two "first message at the same time" races harmless.
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO chat_conversations (id, type, direct_key, last_seq, created_at, updated_at)
            VALUES ({id}, 'direct', {directKey}, 0, {now}, {now})
            ON CONFLICT (direct_key) DO NOTHING
            """, cancellationToken);

        var conversation = await _db.ChatConversations
            .AsNoTracking()
            .FirstAsync(c => c.DirectKey == directKey, cancellationToken);

        foreach (var userId in new[] { userA, userB })
        {
            await _db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO chat_participants (conversation_id, user_id, last_delivered_seq, last_read_seq, joined_at)
                VALUES ({conversation.Id}, {userId}, 0, 0, {now})
                ON CONFLICT (conversation_id, user_id) DO NOTHING
                """, cancellationToken);
        }

        return conversation;
    }

    public async Task<ChatConversation> AppendMessageAsync(
        ChatMessage message, Guid? attachAttachmentId, IReadOnlyCollection<Guid> offerIds,
        DateTimeOffset now, CancellationToken cancellationToken = default)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken);

        // The row lock serialises concurrent senders: each one sees the previous last_seq.
        // The CTE keeps the statement composable (EF refuses SQL it would have to wrap itself).
        var sequences = await _db.Database.SqlQuery<long>($"""
            WITH updated AS (
                UPDATE chat_conversations
                SET last_seq = last_seq + 1, last_message_at = {now}, updated_at = {now}
                WHERE id = {message.ConversationId}
                RETURNING last_seq
            )
            SELECT last_seq AS "Value" FROM updated
            """).ToListAsync(cancellationToken);
        var seq = sequences.Single();

        message.Seq = seq;
        _db.ChatMessages.Add(message);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
            when (exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            await transaction.RollbackAsync(cancellationToken);
            _db.Entry(message).State = EntityState.Detached;
            throw new DuplicateChatMessageException();
        }

        if (offerIds.Count > 0)
        {
            _db.ChatMessageOffers.AddRange(
                offerIds.Distinct().Select(offerId => new ChatMessageOffer
                {
                    MessageId = message.Id,
                    OfferId = offerId
                }));
            await _db.SaveChangesAsync(cancellationToken);
        }

        // The sender has seen their own message: unread stays last_seq - last_read_seq for both.
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE chat_participants
            SET last_delivered_seq = GREATEST(last_delivered_seq, {seq}),
                last_read_seq = GREATEST(last_read_seq, {seq})
            WHERE conversation_id = {message.ConversationId} AND user_id = {message.SenderId}
            """, cancellationToken);

        if (attachAttachmentId is { } attachmentId)
        {
            // Conditional: two concurrent sends of the same pending attachment cannot both win.
            var claimed = await _db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE chat_attachments SET status = 'attached', updated_at = {now}
                WHERE id = {attachmentId} AND status = 'pending'
                """, cancellationToken);
            if (claimed == 0)
            {
                await transaction.RollbackAsync(cancellationToken);
                _db.ChangeTracker.Clear();
                throw new AttachmentAlreadyUsedException();
            }
        }

        await transaction.CommitAsync(cancellationToken);
        _db.ChangeTracker.Clear();

        return await _db.ChatConversations
            .AsNoTracking()
            .FirstAsync(c => c.Id == message.ConversationId, cancellationToken);
    }

    public async Task<int> MarkDeliveredAsync(
        Guid conversationId, Guid recipientUserId, long upToSeq, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var affected = await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE chat_messages
            SET delivered_at = {now}, updated_at = {now}
            WHERE conversation_id = {conversationId} AND seq <= {upToSeq}
              AND sender_id <> {recipientUserId} AND delivered_at IS NULL
            """, cancellationToken);

        await AdvanceWatermarksAsync(
            conversationId, recipientUserId, upToSeq, read: false, now, cancellationToken);

        return affected;
    }

    public async Task<int> MarkReadAsync(
        Guid conversationId, Guid recipientUserId, long upToSeq, DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        // A read message is always delivered, so a missing delivered_at is filled here.
        var affected = await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE chat_messages
            SET delivered_at = COALESCE(delivered_at, {now}), read_at = {now}, updated_at = {now}
            WHERE conversation_id = {conversationId} AND seq <= {upToSeq}
              AND sender_id <> {recipientUserId} AND read_at IS NULL
            """, cancellationToken);

        await AdvanceWatermarksAsync(
            conversationId, recipientUserId, upToSeq, read: true, now, cancellationToken);

        return affected;
    }

    private async Task AdvanceWatermarksAsync(
        Guid conversationId, Guid userId, long upToSeq, bool read, DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE chat_participants
            SET last_delivered_seq = GREATEST(last_delivered_seq, {upToSeq}),
                last_read_seq = CASE WHEN {read} THEN GREATEST(last_read_seq, {upToSeq}) ELSE last_read_seq END
            WHERE conversation_id = {conversationId} AND user_id = {userId}
            """, cancellationToken);

        // Lets GET /conversations?updatedSince return threads whose ticks changed, not only new messages.
        await _db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE chat_conversations SET updated_at = {now} WHERE id = {conversationId}
            """, cancellationToken);
    }

    public Task<ChatParticipant?> FindParticipantAsync(
        Guid conversationId, Guid userId, CancellationToken cancellationToken = default) =>
        _db.ChatParticipants
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.ConversationId == conversationId && p.UserId == userId, cancellationToken);

    public async Task<IReadOnlyList<ChatParticipant>> GetParticipantsAsync(
        IReadOnlyCollection<Guid> conversationIds, CancellationToken cancellationToken = default) =>
        await _db.ChatParticipants
            .AsNoTracking()
            .Where(p => conversationIds.Contains(p.ConversationId))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Guid>> GetConversationIdsForUserAsync(
        Guid userId, CancellationToken cancellationToken = default) =>
        await _db.ChatParticipants
            .AsNoTracking()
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
