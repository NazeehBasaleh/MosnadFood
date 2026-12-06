using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Orders;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Employee;

/// <summary>
/// Typed API client for employee daily session evaluation, active menu, and personal order lifecycle.
/// </summary>
public interface IEmployeeOrderingApiClient
{
    Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<ActiveMenuResponseDto>> GetActiveMenuAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<MyTodayOrderDto>> GetMyTodayAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> UpsertMyTodayAsync(
        UpsertMyTodayOrderRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> SubmitMyTodayAsync(
        SubmitMyTodayOrderRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> ReviseMyTodayAsync(
        ReviseAndSubmitMyOrderRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> CancelMyTodayAsync(
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetMyHistoryAsync(
        MyOrdersQueryDto query,
        CancellationToken cancellationToken = default);

    Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(
        int orderId,
        CancellationToken cancellationToken = default);
}
