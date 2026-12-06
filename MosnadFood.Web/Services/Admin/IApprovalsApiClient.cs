using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client covering all four <c>api/v1/approvals</c> endpoints.
/// </summary>
public interface IApprovalsApiClient
{
    Task<ApiResult<PagedResponseDto<PendingApprovalOrderDto>>> GetPendingAsync(
        PendingApprovalsQueryDto query,
        CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> ApproveAsync(
        int orderId,
        OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> RejectAsync(
        int orderId,
        OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<PagedResponseDto<OrderApprovalHistoryDto>>> GetHistoryAsync(
        ApprovalHistoryQueryDto query,
        CancellationToken cancellationToken = default);
}
