using MasnadFood.Core.Contracts.AuditLogs;
using MasnadFood.Core.Contracts.Common;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class AuditLogsApiClient(IApiClient apiClient) : IAuditLogsApiClient
{
    public Task<ApiResult<PagedResponseDto<AuditLogDto>>> GetAuditLogsAsync(
        AuditLogsQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("fromUtc", query.FromUtc)
            .Add("toUtc", query.ToUtc)
            .Add("actorUserId", query.ActorUserId)
            .AddEnum("actorType", query.ActorType)
            .Add("action", query.Action)
            .Add("entityType", query.EntityType)
            .Add("entityId", query.EntityId)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .BuildUrl("audit-logs");

        return apiClient.GetAsync<PagedResponseDto<AuditLogDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }
}
