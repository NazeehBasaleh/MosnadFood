using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Orders;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Employee;

public sealed class EmployeeOrderingApiClient(IApiClient apiClient) : IEmployeeOrderingApiClient
{
    public Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<CurrentDailySessionDto>(
            "daily-sessions/current",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<ActiveMenuResponseDto>> GetActiveMenuAsync(CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<ActiveMenuResponseDto>(
            "food-items/menu",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<MyTodayOrderDto>> GetMyTodayAsync(CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<MyTodayOrderDto>(
            "orders/my-today",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<OrderDetailDto>> UpsertMyTodayAsync(
        UpsertMyTodayOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PutAsync<UpsertMyTodayOrderRequestDto, OrderDetailDto>(
            "orders/my-today",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<OrderDetailDto>> SubmitMyTodayAsync(
        SubmitMyTodayOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<SubmitMyTodayOrderRequestDto, OrderDetailDto>(
            "orders/my-today/submit",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<OrderDetailDto>> ReviseMyTodayAsync(
        ReviseAndSubmitMyOrderRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<ReviseAndSubmitMyOrderRequestDto, OrderDetailDto>(
            "orders/my-today/revise",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<OrderDetailDto>> CancelMyTodayAsync(
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<ConcurrencyCommandDto, OrderDetailDto>(
            "orders/my-today/cancel",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetMyHistoryAsync(
        MyOrdersQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("fromDate", query.FromDate)
            .Add("toDate", query.ToDate)
            .AddEnum("status", query.Status)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .BuildUrl("orders/my-history");

        return apiClient.GetAsync<PagedResponseDto<OrderSummaryDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<OrderDetailDto>> GetOrderByIdAsync(
        int orderId,
        CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<OrderDetailDto>(
            $"orders/{orderId}",
            requiresAuthentication: true,
            cancellationToken);
}
