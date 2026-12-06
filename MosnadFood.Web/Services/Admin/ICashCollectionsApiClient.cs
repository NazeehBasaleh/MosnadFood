using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Payments;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client covering all four administrative cash-collection and payment-ledger endpoints.
/// </summary>
public interface ICashCollectionsApiClient
{
    Task<ApiResult<DailySessionCollectionsDto>> GetSessionCollectionsAsync(
        int dailySessionId,
        DailySessionCollectionsQueryDto query,
        CancellationToken cancellationToken = default);

    Task<ApiResult<OrderPaymentOperationResultDto>> CollectOrderExcessAsync(
        int orderId,
        CollectOrderExcessRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<OrderPaymentOperationResultDto>> ReverseOrderPaymentAsync(
        int paymentId,
        ReverseOrderPaymentRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<PagedResponseDto<OrderPaymentLedgerItemDto>>> GetLedgerHistoryAsync(
        OrderPaymentsQueryDto query,
        CancellationToken cancellationToken = default);
}
