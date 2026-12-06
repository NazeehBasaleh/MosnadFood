using MasnadFood.Core.Contracts.Auth;

namespace MasnadFood.Api.Features.Auth;

public interface IAuthService
{
    Task<LoginResponseDto> LoginAsync(LoginRequestDto request, CancellationToken cancellationToken);

    Task<LoginResponseDto> ChangePasswordAsync(
        Guid userId,
        ChangePasswordRequestDto request,
        CancellationToken cancellationToken);

    Task LogoutAsync(Guid userId, CancellationToken cancellationToken);

    Task<CurrentUserDto> GetMeAsync(Guid userId, CancellationToken cancellationToken);
}
