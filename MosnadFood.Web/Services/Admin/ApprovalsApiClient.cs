using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class ApprovalsApiClient(IApiClient apiClient) : IApprovalsApiClient
{
    public Task<ApiResult<PagedResponseDto<PendingApprovalOrderDto>>> GetPendingAsync(
        PendingApprovalsQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("dailySessionId", query.DailySessionId)
            .Add("businessDate", query.BusinessDate)
            .Add("isSelfApprovalOnly", query.IsSelfApprovalOnly)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .BuildUrl("approvals/pending");

        return apiClient.GetAsync<PagedResponseDto<PendingApprovalOrderDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<OrderDetailDto>> ApproveAsync(
        int orderId,
        OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<OrderApprovalDecisionRequestDto, OrderDetailDto>(
            $"approvals/{orderId}/approve",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<OrderDetailDto>> RejectAsync(
        int orderId,
        OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<OrderApprovalDecisionRequestDto, OrderDetailDto>(
            $"approvals/{orderId}/reject",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<PagedResponseDto<OrderApprovalHistoryDto>>> GetHistoryAsync(
        ApprovalHistoryQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("dailySessionId", query.DailySessionId)
            .Add("businessDate", query.BusinessDate)
            .AddEnum("decision", query.Decision)
            .Add("reviewedByUserId", query.ReviewedByUserId)
            .Add("isSelfApprovalOnly", query.IsSelfApprovalOnly)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .BuildUrl("approvals/history");

        return apiClient.GetAsync<PagedResponseDto<OrderApprovalHistoryDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }
}
