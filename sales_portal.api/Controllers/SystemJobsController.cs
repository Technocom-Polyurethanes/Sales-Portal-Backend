using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using sales_portal.api.Authorization;
using sales_portal.core.DTOs;
using sales_portal.core.Jobs;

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
}
