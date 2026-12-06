using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Orders;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client for administrative daily sessions and order queries.
/// Read-only order inspection guarantees administrators never place orders on behalf of employees.
/// </summary>
public interface IAdminDailyOrdersApiClient
{
    Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(
        CancellationToken cancellationToken = default);

    Task<ApiResult<PagedResponseDto<DailySessionSummaryDto>>> GetSessionsAsync(
        DailySessionsQueryDto query,
        CancellationToken cancellationToken = default);

    Task<ApiResult<DailySessionDetailDto>> GetSessionByIdAsync(
        int dailySessionId,
        CancellationToken cancellationToken = default);

    Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetOrdersAsync(
        AdminOrdersQueryDto query,
        CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(
        int orderId,
        CancellationToken cancellationToken = default);
}
