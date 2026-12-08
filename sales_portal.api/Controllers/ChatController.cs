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
    private readonly IChatAttachmentService _attachments;

    public ChatController(IChatService chat, IChatAttachmentService attachments)
    {
        _chat = chat;
        _attachments = attachments;
    }

    private Guid Me => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id
        : Guid.Empty;

    [EnableRateLimiting("chat-search")]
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

    [NoAudit("Private chat content is never written to the audit log.")]
    [EnableRateLimiting("chat-upload")]
    [RequestSizeLimit(12 * 1024 * 1024)]
    [HttpPost("attachments")]
    public async Task<ActionResult<ChatAttachmentDto>> UploadAttachment(
        [FromForm] IFormFile? file,
        [FromForm] IFormFile? thumbnail,
        [FromForm] int? width,
        [FromForm] int? height,
        CancellationToken cancellationToken)
    {
        if (file is null) return BadRequest();

        await using var content = file.OpenReadStream();
        await using var thumbnailStream = thumbnail?.OpenReadStream();
        return Ok(await _attachments.UploadAsync(
            Me, content, file.Length, file.FileName, file.ContentType,
            thumbnailStream, thumbnail?.Length ?? 0, width, height, cancellationToken));
    }

    [HttpGet("attachments/{id:guid}/file")]
    public Task<IActionResult> GetAttachment(Guid id, CancellationToken cancellationToken) =>
        ServeAsync(id, thumbnail: false, cancellationToken);

    [HttpGet("attachments/{id:guid}/thumbnail")]
    public Task<IActionResult> GetThumbnail(Guid id, CancellationToken cancellationToken) =>
        ServeAsync(id, thumbnail: true, cancellationToken);

    private async Task<IActionResult> ServeAsync(Guid id, bool thumbnail, CancellationToken cancellationToken)
    {
        var file = await _attachments.OpenAsync(Me, id, thumbnail, cancellationToken);
        Response.Headers["X-Content-Type-Options"] = "nosniff";

        if (!file.Inline)
        {
            // Header values must be ASCII; the real name travels in filename* (RFC 6266).
            var fallback = new string(file.FileName
                .Where(c => c < 0x80 && c != '"' && c != '\\')
                .ToArray());
            if (fallback.Length == 0) fallback = "download";
            Response.Headers.ContentDisposition =
                $"attachment; filename=\"{fallback}\"; filename*=UTF-8''{Uri.EscapeDataString(file.FileName)}";
        }

        return File(file.Content, file.ContentType, enableRangeProcessing: true);
    }
}
