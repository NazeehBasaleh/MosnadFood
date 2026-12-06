using MasnadFood.Core.Contracts.Common;

namespace MosnadFood.Web.Services.Api;

/// <summary>
/// Typed API client for anonymous backend liveness and readiness diagnostics.
/// </summary>
public interface IHealthApiClient
{
    Task<ApiResult<HealthStatusDto>> GetLivenessAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<HealthStatusDto>> GetReadinessAsync(CancellationToken cancellationToken = default);
}
