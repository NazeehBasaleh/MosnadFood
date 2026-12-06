using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.Approvals;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Administrative approval and rejection workflow for daily employee lunch orders
/// exceeding the session's basic daily budget.
/// </summary>
[ApiController]
[Route("api/v1/approvals")]
[Authorize(Policy = SecurityPolicies.AdminOnly)]
public sealed class ApprovalsController(
    IApprovalsService approvalsService,
    IApprovalQueryService approvalQueryService,
    ICurrentUserService currentUserService) : ControllerBase
{
    /// <summary>
    /// Lists all pending excess orders awaiting administrative review across open or closed sessions.
    /// </summary>
    [HttpGet("pending")]
    [ProducesResponseType(typeof(PagedResponseDto<PendingApprovalOrderDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResponseDto<PendingApprovalOrderDto>>> GetPending(
        [FromQuery] PendingApprovalsQueryDto query,
        CancellationToken cancellationToken)
    {
        var adminUserId = currentUserService.GetRequiredUserId();
        var result = await approvalQueryService.GetPendingAsync(adminUserId, query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Records an immutable Approved decision for the order's expected OrderRevision and RowVersion,
    /// converting the order to Confirmed with a collectible employee excess obligation.
    /// </summary>
    [HttpPost("{orderId:int}/approve")]
    [ProducesResponseType(typeof(OrderDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<OrderDetailDto>> Approve(
        int orderId,
        [FromBody] OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken)
    {
        var adminUserId = currentUserService.GetRequiredUserId();
        var result = await approvalsService.ApproveAsync(adminUserId, orderId, request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Records an immutable Rejected decision for the order's expected OrderRevision and RowVersion
    /// without generating any meal or cash collection obligation.
    /// </summary>
    [HttpPost("{orderId:int}/reject")]
    [ProducesResponseType(typeof(OrderDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<OrderDetailDto>> Reject(
        int orderId,
        [FromBody] OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken)
    {
        var adminUserId = currentUserService.GetRequiredUserId();
        var result = await approvalsService.RejectAsync(adminUserId, orderId, request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Lists immutable historical approval and rejection decisions with administrative filters and self-approval indicators.
    /// </summary>
    [HttpGet("history")]
    [ProducesResponseType(typeof(PagedResponseDto<OrderApprovalHistoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResponseDto<OrderApprovalHistoryDto>>> GetHistory(
        [FromQuery] ApprovalHistoryQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await approvalQueryService.GetHistoryAsync(query, cancellationToken);
        return Ok(result);
    }
}
