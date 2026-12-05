using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using sales_portal.api.Authorization;
using sales_portal.core.Audit;
using sales_portal.core.DTOs;
using sales_portal.core.Jobs;
using sales_portal.domain.Models;

namespace sales_portal.api.Controllers;

/// <summary>
/// Admin view of every user's background jobs, so failed work can be found without asking
/// the user. Read only: retrying stays with the job's owner.
/// </summary>
[Route("api/system/jobs")]
[ApiController]
[Authorize(Policy = Policies.ManageUsers)]
public class SystemJobsController(IJobService jobs) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<List<AdminJobDto>>> List(
        [FromQuery] string? status,
        [FromQuery] int limit = 50,
        CancellationToken cancellationToken = default)
    {
        return Ok(await jobs.ListAllAsync(status, limit, cancellationToken));
    }

    [NoAudit("Admin retry of a failed job; the job row records the change.")]
    [HttpPost("{id:guid}/retry")]
    public async Task<ActionResult<AdminJobDto>> Retry(
        Guid id,
        CancellationToken cancellationToken)
    {
        var job = await jobs.AdminRetryAsync(id, cancellationToken);
        return job is null ? NotFound() : Ok(JobMapper.ToAdminDto(job));
    }
}
