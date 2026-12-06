using MasnadFood.Core.Contracts.Auth;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Auth;

public sealed class AuthApiClient(IApiClient apiClient) : IAuthApiClient
{
    public Task<ApiResult<LoginResponseDto>> LoginAsync(
        LoginRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<LoginRequestDto, LoginResponseDto>(
            "auth/login",
            request,
            requiresAuthentication: false,
            cancellationToken);
    }

    public Task<ApiResult<CurrentUserDto>> GetMeAsync(
        CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<CurrentUserDto>(
            "auth/me",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<LoginResponseDto>> ChangePasswordAsync(
        ChangePasswordRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<ChangePasswordRequestDto, LoginResponseDto>(
            "auth/change-password",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult> LogoutAsync(
        CancellationToken cancellationToken = default) =>
        apiClient.PostNoContentAsync(
            "auth/logout",
            requiresAuthentication: true,
            cancellationToken);
}
