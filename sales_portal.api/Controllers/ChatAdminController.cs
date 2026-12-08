using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using sales_portal.api.Authorization;
using sales_portal.core.Audit;
using sales_portal.core.DTOs;
using sales_portal.core.IService;

namespace sales_portal.api.Controllers;

/// <summary>
/// Admin-only chat storage tools. Nothing here returns a file name, a user, a conversation or
/// any message content; the purge only deletes old attachment files.
/// </summary>
[Route("api/chat/admin/storage")]
[ApiController]
[Authorize(Policy = Policies.ManageUsers)]
public class ChatAdminController : ControllerBase
{
    private readonly IChatStorageService _storage;

    public ChatAdminController(IChatStorageService storage) => _storage = storage;

    private Guid Me => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id
        : Guid.Empty;

    [HttpGet]
    public async Task<ActionResult<ChatStorageStatsDto>> Get(CancellationToken cancellationToken)
    {
        return Ok(await _storage.GetStatsAsync(cancellationToken));
    }

    [NoAudit("The preview deletes nothing.")]
    [HttpPost("purge/preview")]
    public async Task<ActionResult<ChatPurgePreviewDto>> Preview(
        [FromBody] ChatPurgeCriteriaDto criteria,
        CancellationToken cancellationToken)
    {
        return Ok(await _storage.PreviewAsync(criteria, cancellationToken));
    }

    [NoAudit("The purge job writes its own audit event with the criteria, files and bytes.")]
    [HttpPost("purge")]
    public async Task<ActionResult<ChatPurgeJobDto>> Purge(
        [FromBody] ChatPurgeRequestDto request,
        CancellationToken cancellationToken)
    {
        return Ok(await _storage.StartPurgeAsync(Me, request, cancellationToken));
    }

    [HttpGet("purge/{jobId:guid}")]
    public async Task<ActionResult<ChatPurgeJobDto>> GetJob(
        Guid jobId, CancellationToken cancellationToken)
    {
        var job = await _storage.GetJobAsync(jobId, cancellationToken);
        return job is null ? NotFound() : Ok(job);
    }
}
