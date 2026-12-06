using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Payments;

namespace MasnadFood.Api.Features.Payments;

public interface IPaymentQueryService
{
    Task<DailySessionCollectionsDto> GetDailySessionCollectionsAsync(
        int dailySessionId,
        DailySessionCollectionsQueryDto query,
        CancellationToken cancellationToken);

    Task<PagedResponseDto<OrderPaymentLedgerItemDto>> GetLedgerHistoryAsync(
        OrderPaymentsQueryDto query,
        CancellationToken cancellationToken);
}
