using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Orders;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class AdminDailyOrdersApiClient(IApiClient apiClient) : IAdminDailyOrdersApiClient
{
    public Task<ApiResult<CurrentDailySessionDto>> GetCurrentSessionAsync(
        CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<CurrentDailySessionDto>(
            "daily-sessions/current",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<PagedResponseDto<DailySessionSummaryDto>>> GetSessionsAsync(
        DailySessionsQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("fromDate", query.FromDate)
            .Add("toDate", query.ToDate)
            .AddEnum("status", query.Status)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .BuildUrl("daily-sessions");

        return apiClient.GetAsync<PagedResponseDto<DailySessionSummaryDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<DailySessionDetailDto>> GetSessionByIdAsync(
        int dailySessionId,
        CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<DailySessionDetailDto>(
            $"daily-sessions/{dailySessionId}",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<PagedResponseDto<OrderSummaryDto>>> GetOrdersAsync(
        AdminOrdersQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("dailySessionId", query.DailySessionId)
            .Add("businessDate", query.BusinessDate)
            .AddEnum("status", query.Status)
            .Add("userId", query.UserId)
            .Add("requiresApprovalOnly", query.RequiresApprovalOnly)
            .AddEnum("excessPaymentStatus", query.ExcessPaymentStatus)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .BuildUrl("orders");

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
