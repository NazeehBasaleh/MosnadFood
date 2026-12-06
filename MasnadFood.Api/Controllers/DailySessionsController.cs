using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Provides read-only daily lunch session status, participant eligibility, and administrative session summaries.
/// Automatic opening and closing lifecycle operations are executed internally without public manual open/close endpoints.
/// </summary>
[ApiController]
[Route("api/v1/daily-sessions")]
public sealed class DailySessionsController(
    IDailySessionsService dailySessionsService,
    ICurrentUserService currentUserService) : ControllerBase
{
    /// <summary>
    /// Evaluates today's authoritative ordering window, immutable session snapshots,
    /// caller eligibility, and the caller's own order status without performing writes.
    /// </summary>
    [HttpGet("current")]
    [Authorize(Policy = SecurityPolicies.AuthenticatedActiveUser)]
    [ProducesResponseType(typeof(CurrentDailySessionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<CurrentDailySessionDto>> GetCurrent(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var current = await dailySessionsService.GetCurrentAsync(userId, cancellationToken);
        return Ok(current);
    }

    /// <summary>
    /// Lists persisted daily lunch sessions with date-range, status filtering, and financial summaries.
    /// Does not fabricate virtual rows for missing dates.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(PagedResponseDto<DailySessionSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResponseDto<DailySessionSummaryDto>>> GetPaged(
        [FromQuery] DailySessionsQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await dailySessionsService.GetPagedAsync(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Returns full financial breakdown, order status counts, snapshots, and advisory workflow availability
    /// for a single persisted daily session.
    /// </summary>
    [HttpGet("{id:int}")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(DailySessionDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DailySessionDetailDto>> GetById(
        int id,
        CancellationToken cancellationToken)
    {
        var detail = await dailySessionsService.GetByIdAsync(id, cancellationToken);
        return Ok(detail);
    }
}
