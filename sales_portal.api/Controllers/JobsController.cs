using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using sales_portal.core.Audit;
using sales_portal.core.DTOs;
using sales_portal.core.Exceptions;
using sales_portal.core.Jobs;

namespace sales_portal.api.Controllers;

/// <summary>Read and manage the caller's own durable jobs. Another user's job is always a 404.</summary>
[Route("api/jobs")]
[ApiController]
[Authorize]
public class JobsController(IJobService jobs) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<JobDto>>> List(
        [FromQuery] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        return Ok(await jobs.ListMineAsync(CurrentUserId(), limit, cancellationToken));
    }

    [HttpGet("{id:guid}")]
    public async Task<ActionResult<JobDto>> Get(
        Guid id,
        CancellationToken cancellationToken)
    {
        var job = await jobs.GetMineAsync(id, CurrentUserId(), cancellationToken);
        return job is null ? NotFound() : Ok(job);
    }

    [NoAudit("The job row records who requested the change.")]
    [HttpPost("{id:guid}/cancel")]
    public async Task<ActionResult<JobDto>> Cancel(
        Guid id,
        CancellationToken cancellationToken)
    {
        var job = await jobs.CancelAsync(id, CurrentUserId(), cancellationToken);
        return job is null ? NotFound() : Ok(job);
    }

    [NoAudit("The job row records who requested the change.")]
    [HttpPost("{id:guid}/retry")]
    public async Task<ActionResult<JobDto>> Retry(
        Guid id,
        CancellationToken cancellationToken)
    {
        var job = await jobs.RetryAsync(id, CurrentUserId(), cancellationToken);
        return job is null ? NotFound() : Ok(job);
    }

    private Guid CurrentUserId()
    {
        var rawId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(rawId, out var id)
            ? id
            : throw new ValidationException("The request has no user.");
    }
}
