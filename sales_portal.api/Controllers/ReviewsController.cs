using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using sales_portal.api.Authorization;
using sales_portal.core.DTOs;
using sales_portal.core.IService;

namespace sales_portal.api.Controllers;

[Route("api/[controller]")]
[ApiController]
[Authorize(Policy = Policies.ReviewsView)]
public class ReviewsController : ControllerBase
{
    private readonly IReviewService _reviewService;

    public ReviewsController(IReviewService reviewService)
    {
        _reviewService = reviewService;
    }

    [HttpGet("queue")]
    public async Task<ActionResult<PaginatedResultDto<ReviewQueueItemDto>>> GetQueue(
        [FromQuery] ReviewQueueQueryDto query,
        CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();
        return Ok(await _reviewService.GetQueueAsync(query, userId.Value, cancellationToken));
    }

    [HttpGet("summary")]
    public async Task<ActionResult<ReviewSummaryDto>> GetSummary(CancellationToken cancellationToken)
    {
        var userId = CurrentUserId();
        if (userId is null) return Unauthorized();
        return Ok(await _reviewService.GetSummaryAsync(userId.Value, cancellationToken));
    }

    private Guid? CurrentUserId()
    {
        var rawId = User.FindFirstValue(ClaimTypes.NameIdentifier);
        return Guid.TryParse(rawId, out var id) ? id : null;
    }
}
