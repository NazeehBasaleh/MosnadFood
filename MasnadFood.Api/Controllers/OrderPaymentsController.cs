using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.Payments;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Payments;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Manages append-only excess cash collection reversals and administrative payment ledger queries.
/// </summary>
[ApiController]
[Route("api/v1/order-payments")]
[Authorize(Policy = SecurityPolicies.AdminOnly)]
public sealed class OrderPaymentsController(
    IOrderPaymentsService orderPaymentsService,
    IPaymentQueryService paymentQueryService,
    ICurrentUserService currentUserService) : ControllerBase
{
    /// <summary>
    /// Records an append-only compensating reversal for an active excess cash collection transaction.
    /// </summary>
    [HttpPost("{id:int}/reverse")]
    [ProducesResponseType(typeof(OrderPaymentOperationResultDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    public async Task<ActionResult<OrderPaymentOperationResultDto>> Reverse(
        int id,
        [FromBody] ReverseOrderPaymentRequestDto request,
        CancellationToken cancellationToken)
    {
        var adminUserId = currentUserService.GetRequiredUserId();
        var result = await orderPaymentsService.ReverseOrderPaymentAsync(adminUserId, id, request, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Lists append-only order payment collection and reversal transactions with operational filters.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResponseDto<OrderPaymentLedgerItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PagedResponseDto<OrderPaymentLedgerItemDto>>> GetLedgerHistory(
        [FromQuery] OrderPaymentsQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await paymentQueryService.GetLedgerHistoryAsync(query, cancellationToken);
        return Ok(result);
    }
}
