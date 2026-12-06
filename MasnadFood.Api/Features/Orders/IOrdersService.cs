using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Orders;

namespace MasnadFood.Api.Features.Orders;

public interface IOrdersService
{
    Task<OrderDetailDto> UpsertMyTodayDraftAsync(
        Guid userId,
        UpsertMyTodayOrderRequestDto request,
        CancellationToken cancellationToken);

    Task<OrderDetailDto> SubmitMyTodayAsync(
        Guid userId,
        SubmitMyTodayOrderRequestDto request,
        CancellationToken cancellationToken);

    Task<OrderDetailDto> ReviseAndSubmitMyTodayAsync(
        Guid userId,
        ReviseAndSubmitMyOrderRequestDto request,
        CancellationToken cancellationToken);

    Task<OrderDetailDto> CancelMyTodayAsync(
        Guid userId,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken);
}
