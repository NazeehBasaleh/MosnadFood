using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Orders;

namespace MasnadFood.Api.Features.Approvals;

public interface IApprovalsService
{
    Task<OrderDetailDto> ApproveAsync(
        Guid actorAdminId,
        int orderId,
        OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken);

    Task<OrderDetailDto> RejectAsync(
        Guid actorAdminId,
        int orderId,
        OrderApprovalDecisionRequestDto request,
        CancellationToken cancellationToken);
}
