using MasnadFood.Core.Contracts.SystemSettings;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class SystemSettingsApiClient(IApiClient apiClient) : ISystemSettingsApiClient
{
    public Task<ApiResult<SystemSettingDto>> GetAsync(CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<SystemSettingDto>(
            "system-settings",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<SystemSettingDto>> UpdateAsync(
        UpdateSystemSettingRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PutAsync<UpdateSystemSettingRequestDto, SystemSettingDto>(
            "system-settings",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }
}
