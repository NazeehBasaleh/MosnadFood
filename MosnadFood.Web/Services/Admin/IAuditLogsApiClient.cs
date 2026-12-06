using MasnadFood.Core.Contracts.AuditLogs;
using MasnadFood.Core.Contracts.Common;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client for querying immutable administrative audit log entries.
/// </summary>
public interface IAuditLogsApiClient
{
    Task<ApiResult<PagedResponseDto<AuditLogDto>>> GetAuditLogsAsync(
        AuditLogsQueryDto query,
        CancellationToken cancellationToken = default);
}
