using MasnadFood.Core.Contracts.Approvals;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Features.Approvals;

public interface IApprovalQueryService
{
    Task<PagedResponseDto<PendingApprovalOrderDto>> GetPendingAsync(
        Guid actingAdminUserId,
        PendingApprovalsQueryDto query,
        CancellationToken cancellationToken);

    Task<PagedResponseDto<OrderApprovalHistoryDto>> GetHistoryAsync(
        ApprovalHistoryQueryDto query,
        CancellationToken cancellationToken);
}
