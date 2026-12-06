using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;

namespace MasnadFood.Api.Features.Orders;

public interface IOrderQueryService
{
    Task<MyTodayOrderDto> GetMyTodayAsync(Guid userId, CancellationToken cancellationToken);

    Task<PagedResponseDto<OrderSummaryDto>> GetMyHistoryAsync(
        Guid userId,
        MyOrdersQueryDto query,
        CancellationToken cancellationToken);

    Task<OrderDetailDto> GetByIdAsync(
        Guid actorUserId,
        bool isAdmin,
        int orderId,
        CancellationToken cancellationToken);

    Task<PagedResponseDto<OrderSummaryDto>> GetAdminOrdersAsync(
        AdminOrdersQueryDto query,
        CancellationToken cancellationToken);
}
