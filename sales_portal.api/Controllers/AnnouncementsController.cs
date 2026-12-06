using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using sales_portal.api.Authorization;
using sales_portal.core.Audit;
using sales_portal.core.DTOs;
using sales_portal.core.IService;

namespace sales_portal.api.Controllers;

/// <summary>Admin announcements: everyone reads them, only Admin sends and sees receipts.</summary>
[Route("api/chat/announcements")]
[ApiController]
[Authorize]
public class AnnouncementsController : ControllerBase
{
    private readonly IAnnouncementService _announcements;
    private readonly IAuditContext _audit;

    public AnnouncementsController(IAnnouncementService announcements, IAuditContext audit)
    {
        _announcements = announcements;
        _audit = audit;
    }

    private Guid Me => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id
        : Guid.Empty;

    [HttpGet]
    public async Task<ActionResult<AnnouncementListDto>> Get(
        [FromQuery] DateTimeOffset? before,
        [FromQuery] int limit = 30,
        CancellationToken cancellationToken = default)
    {
        return Ok(await _announcements.ListAsync(Me, before, limit, cancellationToken));
    }

    [NoAudit("Marking announcements read is a user action, not an admin change.")]
    [HttpPost("read")]
    public async Task<IActionResult> MarkRead(
        [FromBody] AnnouncementReadRequestDto request,
        CancellationToken cancellationToken)
    {
        await _announcements.MarkReadAsync(Me, request, cancellationToken);
        return NoContent();
    }

    [Audit(AuditActions.AnnouncementSend)]
    [HttpPost]
    [Authorize(Policy = Policies.ManageUsers)]
    public async Task<ActionResult<AnnouncementDto>> Create(
        [FromBody] CreateAnnouncementDto request,
        CancellationToken cancellationToken)
    {
        var announcement = await _announcements.CreateAsync(Me, request, cancellationToken);
        _audit.SetEntity("announcement", announcement.Id, null);
        return Ok(announcement);
    }

    [HttpGet("{id:guid}/receipts")]
    [Authorize(Policy = Policies.ManageUsers)]
    public async Task<ActionResult<AnnouncementReceiptsDto>> Receipts(
        Guid id, CancellationToken cancellationToken)
    {
        return Ok(await _announcements.GetReceiptsAsync(id, cancellationToken));
    }
}
