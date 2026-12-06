using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using sales_portal.core.Audit;
using sales_portal.core.DTOs;
using sales_portal.core.IService;

namespace sales_portal.api.Controllers;

/// <summary>1:1 chat for every signed-in user. Admin has no special access to private threads.</summary>
[Route("api/chat")]
[ApiController]
[Authorize]
public class ChatController : ControllerBase
{
    private readonly IChatService _chat;

    public ChatController(IChatService chat) => _chat = chat;

    private Guid Me => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id
        : Guid.Empty;

    [HttpGet("users/search")]
    public async Task<ActionResult<List<ChatUserSearchResultDto>>> SearchUsers(
        [FromQuery] string? q,
        [FromQuery] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _chat.SearchUsersAsync(Me, q, limit, cancellationToken));
    }

    [HttpGet("conversations")]
    public async Task<ActionResult<List<ConversationSummaryDto>>> GetConversations(
        [FromQuery] DateTimeOffset? updatedSince,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _chat.ListConversationsAsync(Me, updatedSince, cancellationToken));
    }

    [HttpGet("conversations/{id:guid}/messages")]
    public async Task<ActionResult<MessagesPageDto>> GetMessages(
        Guid id,
        [FromQuery] long? before,
        [FromQuery] long? after,
        [FromQuery] int limit = 30,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _chat.GetMessagesAsync(Me, id, before, after, limit, cancellationToken));
    }

    [NoAudit("Private chat content is never written to the audit log.")]
    [EnableRateLimiting("chat-send")]
    [HttpPost("messages")]
    public async Task<ActionResult<SendMessageResponseDto>> SendMessage(
        [FromBody] SendMessageRequestDto request,
        CancellationToken cancellationToken)
    {
        return Ok(await _chat.SendMessageAsync(Me, request, cancellationToken));
    }

    [NoAudit("Private chat content is never written to the audit log.")]
    [HttpPost("conversations/{id:guid}/delivered")]
    public async Task<IActionResult> AckDelivered(
        Guid id,
        [FromBody] ReceiptRequestDto request,
        CancellationToken cancellationToken)
    {
        await _chat.AckDeliveredAsync(Me, id, request.Seq, cancellationToken);
        return NoContent();
    }

    [NoAudit("Private chat content is never written to the audit log.")]
    [HttpPost("conversations/{id:guid}/read")]
    public async Task<IActionResult> AckRead(
        Guid id,
        [FromBody] ReceiptRequestDto request,
        CancellationToken cancellationToken)
    {
        await _chat.AckReadAsync(Me, id, request.Seq, cancellationToken);
        return NoContent();
    }

    [HttpGet("presence")]
    public async Task<ActionResult<PresenceDto>> GetPresence(CancellationToken cancellationToken)
    {
        return Ok(await _chat.GetPresenceAsync(cancellationToken));
    }
}
