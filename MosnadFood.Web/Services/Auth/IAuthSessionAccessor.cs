using MasnadFood.Core.Contracts.Auth;

namespace MosnadFood.Web.Services.Auth;

/// <summary>
/// Circuit-scoped holder for the current user's server-side authentication session and JWT.
/// Full login/logout/password-change workflows are implemented in FE-03 on top of this contract.
/// </summary>
public interface IAuthSessionAccessor
{
    AuthSessionState Current { get; }

    event Action? SessionChanged;

    string? GetValidAccessToken(DateTimeOffset utcNow);

    void SetSession(LoginResponseDto loginResponse);

    void UpdateUser(CurrentUserDto user);

    void Clear();
}
