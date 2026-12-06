using MasnadFood.Core.Contracts.Auth;

namespace MosnadFood.Web.Services.Auth;

/// <summary>
/// Thread-safe, Blazor-circuit-scoped implementation of <see cref="IAuthSessionAccessor"/>.
/// Holds the backend JWT strictly in server memory for the active circuit.
/// </summary>
public sealed class CircuitAuthSessionAccessor : IAuthSessionAccessor
{
    private readonly Lock _syncRoot = new();
    private AuthSessionState _state = AuthSessionState.Anonymous;

    public AuthSessionState Current
    {
        get
        {
            lock (_syncRoot)
            {
                return _state;
            }
        }
    }

    public event Action? SessionChanged;

    public string? GetValidAccessToken(DateTimeOffset utcNow)
    {
        lock (_syncRoot)
        {
            if (!_state.IsExpired(utcNow))
            {
                return _state.AccessToken;
            }
        }
        Clear();
        return null;
    }

    public void SetSession(LoginResponseDto loginResponse)
    {
        ArgumentNullException.ThrowIfNull(loginResponse);

        lock (_syncRoot)
        {
            _state = new AuthSessionState(
                loginResponse.User,
                loginResponse.AccessToken,
                loginResponse.ExpiresAtUtc);
        }

        SessionChanged?.Invoke();
    }

    public void UpdateUser(CurrentUserDto user)
    {
        ArgumentNullException.ThrowIfNull(user);

        lock (_syncRoot)
        {
            _state = _state with { User = user };
        }

        SessionChanged?.Invoke();
    }

    public void Clear()
    {
        lock (_syncRoot)
        {
            if (_state == AuthSessionState.Anonymous)
            {
                return;
            }

            _state = AuthSessionState.Anonymous;
        }

        SessionChanged?.Invoke();
    }
}
