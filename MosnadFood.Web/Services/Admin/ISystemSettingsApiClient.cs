using MasnadFood.Core.Contracts.SystemSettings;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client for global administrative system settings (<c>api/v1/system-settings</c>).
/// </summary>
public interface ISystemSettingsApiClient
{
    Task<ApiResult<SystemSettingDto>> GetAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<SystemSettingDto>> UpdateAsync(
        UpdateSystemSettingRequestDto request,
        CancellationToken cancellationToken = default);
}
