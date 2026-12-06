using MasnadFood.Core.Contracts.Auth;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Auth;

/// <summary>
/// Typed client for <c>/api/v1/auth</c> endpoints.
/// </summary>
public interface IAuthApiClient
{
    Task<ApiResult<LoginResponseDto>> LoginAsync(
        LoginRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<CurrentUserDto>> GetMeAsync(
        CancellationToken cancellationToken = default);

    Task<ApiResult<LoginResponseDto>> ChangePasswordAsync(
        ChangePasswordRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult> LogoutAsync(
        CancellationToken cancellationToken = default);
}
