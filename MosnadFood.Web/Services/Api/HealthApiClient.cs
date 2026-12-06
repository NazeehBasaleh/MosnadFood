using MasnadFood.Core.Contracts.Common;

namespace MosnadFood.Web.Services.Api;

public sealed class HealthApiClient(IApiClient apiClient) : IHealthApiClient
{
    public Task<ApiResult<HealthStatusDto>> GetLivenessAsync(CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<HealthStatusDto>(
            "api/v1/health/live",
            requiresAuthentication: false,
            cancellationToken);

    public Task<ApiResult<HealthStatusDto>> GetReadinessAsync(CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<HealthStatusDto>(
            "api/v1/health/ready",
            requiresAuthentication: false,
            cancellationToken);
}
