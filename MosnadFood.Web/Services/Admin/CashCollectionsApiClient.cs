using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Payments;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class CashCollectionsApiClient(IApiClient apiClient) : ICashCollectionsApiClient
{
    public Task<ApiResult<DailySessionCollectionsDto>> GetSessionCollectionsAsync(
        int dailySessionId,
        DailySessionCollectionsQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .AddEnum("paymentStatus", query.PaymentStatus)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .BuildUrl($"daily-sessions/{dailySessionId}/collections");

        return apiClient.GetAsync<DailySessionCollectionsDto>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<OrderPaymentOperationResultDto>> CollectOrderExcessAsync(
        int orderId,
        CollectOrderExcessRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<CollectOrderExcessRequestDto, OrderPaymentOperationResultDto>(
            $"orders/{orderId}/collection",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<OrderPaymentOperationResultDto>> ReverseOrderPaymentAsync(
        int paymentId,
        ReverseOrderPaymentRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<ReverseOrderPaymentRequestDto, OrderPaymentOperationResultDto>(
            $"order-payments/{paymentId}/reverse",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<PagedResponseDto<OrderPaymentLedgerItemDto>>> GetLedgerHistoryAsync(
        OrderPaymentsQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("dailySessionId", query.DailySessionId)
            .Add("businessDate", query.BusinessDate)
            .Add("orderId", query.OrderId)
            .Add("performedByUserId", query.PerformedByUserId)
            .AddEnum("transactionType", query.TransactionType)
            .Add("fromUtc", query.FromUtc)
            .Add("toUtc", query.ToUtc)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .BuildUrl("order-payments");

        return apiClient.GetAsync<PagedResponseDto<OrderPaymentLedgerItemDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }
}
