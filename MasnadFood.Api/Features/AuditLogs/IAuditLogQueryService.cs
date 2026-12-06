using MasnadFood.Core.Contracts.AuditLogs;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Features.AuditLogs;

public interface IAuditLogQueryService
{
    Task<PagedResponseDto<AuditLogDto>> GetPagedAsync(
        AuditLogsQueryDto query,
        CancellationToken cancellationToken);
}
