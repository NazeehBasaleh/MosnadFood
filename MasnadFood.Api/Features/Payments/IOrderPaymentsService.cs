using MasnadFood.Core.Contracts.Payments;

namespace MasnadFood.Api.Features.Payments;

public interface IOrderPaymentsService
{
    Task<OrderPaymentOperationResultDto> CollectOrderExcessAsync(
        Guid actorAdminId,
        int orderId,
        CollectOrderExcessRequestDto request,
        CancellationToken cancellationToken);

    Task<OrderPaymentOperationResultDto> ReverseOrderPaymentAsync(
        Guid actorAdminId,
        int paymentId,
        ReverseOrderPaymentRequestDto request,
        CancellationToken cancellationToken);
}
