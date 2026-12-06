using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using sales_portal.core.Chat;
using sales_portal.core.IService;

namespace sales_portal.api.Chat;

/// <summary>
/// The chat accelerator. Every method re-checks that the caller is a participant, and every
/// connection joins a group named after its user id so the server can route events per user.
/// REST works on its own; this hub only delivers events sooner.
/// </summary>
[Authorize]
public class ChatHub : Hub
{
    private readonly IChatService _chat;
    private readonly IChatPresenceTracker _presence;

    public ChatHub(IChatService chat, IChatPresenceTracker presence)
    {
        _chat = chat;
        _presence = presence;
    }

    private Guid UserId => Guid.TryParse(Context.UserIdentifier, out var id) ? id : Guid.Empty;

    public override async Task OnConnectedAsync()
    {
        if (UserId != Guid.Empty)
        {
            _presence.Connected(UserId);
            await Groups.AddToGroupAsync(Context.ConnectionId, GroupFor(UserId));
        }

        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        if (UserId != Guid.Empty) _presence.Disconnected(UserId);
        await base.OnDisconnectedAsync(exception);
    }

    public Task Ack(Guid conversationId, long seq) =>
        _chat.AckDeliveredAsync(UserId, conversationId, seq, Context.ConnectionAborted);

    public Task Read(Guid conversationId, long seq) =>
        _chat.AckReadAsync(UserId, conversationId, seq, Context.ConnectionAborted);

    /// <summary>Transient: never stored. Unauthorized calls are ignored without confirming anything.</summary>
    public Task Typing(Guid conversationId, bool isTyping) =>
        _chat.SetTypingAsync(UserId, conversationId, isTyping, Context.ConnectionAborted);

    public static string GroupFor(Guid userId) => userId.ToString();
}
