using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Features.Payments;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Payments;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Manages daily employee lunch orders, draft persistence, submission, atomic revision/resubmission,
/// cancellation, personal order history, and administrative order queries.
/// </summary>
[ApiController]
[Route("api/v1/orders")]
public sealed class OrdersController(
    IOrdersService ordersService,
    IOrderQueryService orderQueryService,
    IOrderPaymentsService orderPaymentsService,
    ICurrentUserService currentUserService) : ControllerBase
{
    /// <summary>
    /// Returns today's ordering window evaluation, the current user's order (if any), and action capabilities.
    /// </summary>
    [HttpGet("my-today")]
    [Authorize(Policy = SecurityPolicies.ActiveEmployee)]
    [ProducesResponseType(typeof(MyTodayOrderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<MyTodayOrderDto>> GetMyToday(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await orderQueryService.GetMyTodayAsync(userId, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Creates or replaces the current user's draft order for today's open session using live menu price validation.
    /// </summary>
    [HttpPut("my-today")]
    [Authorize(Policy = SecurityPolicies.ActiveEmployee)]
    [ProducesResponseType(typeof(OrderDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<OrderDetailDto>> UpsertMyToday(
        [FromBody] UpsertMyTodayOrderRequestDto request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await ordersService.UpsertMyTodayDraftAsync(userId, request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Validates and submits an existing non-empty draft order within today's open window.
    /// Transitions automatically to Confirmed or PendingApproval based on historical session budget snapshots.
    /// </summary>
    [HttpPost("my-today/submit")]
    [Authorize(Policy = SecurityPolicies.ActiveEmployee)]
    [ProducesResponseType(typeof(OrderDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<OrderDetailDto>> SubmitMyToday(
        [FromBody] SubmitMyTodayOrderRequestDto request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await ordersService.SubmitMyTodayAsync(userId, request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Atomically revises and resubmits a PendingApproval, Confirmed, Rejected, or Cancelled order
    /// while preserving historical approvals and accurate OrderRevision progression.
    /// </summary>
    [HttpPost("my-today/revise")]
    [Authorize(Policy = SecurityPolicies.ActiveEmployee)]
    [ProducesResponseType(typeof(OrderDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<OrderDetailDto>> ReviseMyToday(
        [FromBody] ReviseAndSubmitMyOrderRequestDto request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await ordersService.ReviseAndSubmitMyTodayAsync(userId, request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Cancels today's non-cancelled order inside the active ordering window.
    /// </summary>
    [HttpPost("my-today/cancel")]
    [Authorize(Policy = SecurityPolicies.ActiveEmployee)]
    [ProducesResponseType(typeof(OrderDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OrderDetailDto>> CancelMyToday(
        [FromBody] ConcurrencyCommandDto request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await ordersService.CancelMyTodayAsync(userId, request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Lists the authenticated user's own historical and current orders with date-range and status filtering.
    /// </summary>
    [HttpGet("my-history")]
    [Authorize(Policy = SecurityPolicies.ActiveEmployee)]
    [ProducesResponseType(typeof(PagedResponseDto<OrderSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PagedResponseDto<OrderSummaryDto>>> GetMyHistory(
        [FromQuery] MyOrdersQueryDto query,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var result = await orderQueryService.GetMyHistoryAsync(userId, query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Returns order details if the caller owns the order or holds the Admin role.
    /// </summary>
    [HttpGet("{id:int}")]
    [Authorize(Policy = SecurityPolicies.ActiveEmployee)]
    [ProducesResponseType(typeof(OrderDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<OrderDetailDto>> GetById(
        int id,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var isAdmin = currentUserService.IsInRole(RoleNames.Admin);
        var result = await orderQueryService.GetByIdAsync(userId, isAdmin, id, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Lists orders across sessions and employees for administrators with operational and financial filters.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(PagedResponseDto<OrderSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PagedResponseDto<OrderSummaryDto>>> GetAdminPaged(
        [FromQuery] AdminOrdersQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await orderQueryService.GetAdminOrdersAsync(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Registers full cash collection for the approved employee excess obligation of an order.
    /// </summary>
    [HttpPost("{id:int}/collection")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(OrderPaymentOperationResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<OrderPaymentOperationResultDto>> CollectExcess(
        int id,
        [FromBody] CollectOrderExcessRequestDto request,
        CancellationToken cancellationToken)
    {
        var adminUserId = currentUserService.GetRequiredUserId();
        var result = await orderPaymentsService.CollectOrderExcessAsync(adminUserId, id, request, cancellationToken);
        return Ok(result);
    }
}
