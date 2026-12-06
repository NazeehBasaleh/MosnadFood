using System.Security.Claims;
using MasnadFood.Core.Contracts.Auth;
using Microsoft.AspNetCore.Components.Authorization;

namespace MosnadFood.Web.Services.Auth;

/// <summary>
/// Maps an API-verified server circuit session (or initial server ticket lookup) to
/// <see cref="AuthenticationState"/> without exposing JWTs to claims, HTML, JS, or cookies.
/// </summary>
public sealed class CircuitAuthenticationStateProvider : AuthenticationStateProvider, IDisposable
{
    private readonly IAuthSessionAccessor _session;
    private readonly IServerAuthTicketStore? _ticketStore;
    private readonly IHttpContextAccessor? _httpContextAccessor;
    private readonly TimeProvider _timeProvider;
    private bool _hasAttemptedTicketHydration;
    private bool _isHydratingSession;

    public CircuitAuthenticationStateProvider(
        IAuthSessionAccessor session,
        TimeProvider timeProvider,
        IServerAuthTicketStore? ticketStore = null,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        _session = session;
        _timeProvider = timeProvider;
        _ticketStore = ticketStore;
        _httpContextAccessor = httpContextAccessor;
        _session.SessionChanged += OnSessionChanged;
    }

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        var state = ResolveCurrentState();
        if (state.IsExpired(_timeProvider.GetUtcNow()) || state.User is null || !state.User.IsActive)
        {
            return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
        }

        var user = state.User;
        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.UserId.ToString("D")),
            new(ClaimTypes.Name, user.FullName),
            new(PortalPolicies.ActiveClaim, "true"),
            new(PortalPolicies.PasswordChangeClaim, user.MustChangePassword ? "true" : "false")
        ];

        var ticketKey = _httpContextAccessor?.HttpContext?.User.FindFirstValue(IServerAuthTicketStore.TicketKeyClaim);
        if (!string.IsNullOrWhiteSpace(ticketKey))
        {
            claims.Add(new(IServerAuthTicketStore.TicketKeyClaim, ticketKey));
        }

        claims.AddRange(user.Roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(claims, "ApiCircuit"))));
    }

    private AuthSessionState ResolveCurrentState()
    {
        var utcNow = _timeProvider.GetUtcNow();
        var token = _session.GetValidAccessToken(utcNow);
        if (token is not null && _session.Current.User is not null)
        {
            return _session.Current;
        }

        if (_hasAttemptedTicketHydration)
        {
            return AuthSessionState.Anonymous;
        }

        _hasAttemptedTicketHydration = true;

        var ticketKey = _httpContextAccessor?.HttpContext?.User.FindFirstValue(IServerAuthTicketStore.TicketKeyClaim);
        if (!string.IsNullOrWhiteSpace(ticketKey) &&
            _ticketStore is not null &&
            _ticketStore.TryGetSession(ticketKey, out var ticketSession) &&
            !ticketSession.IsExpired(utcNow) &&
            ticketSession.User is not null &&
            !string.IsNullOrWhiteSpace(ticketSession.AccessToken) &&
            ticketSession.ExpiresAtUtc.HasValue)
        {
            // Hydrate the circuit session before initial page OnInitializedAsync() API calls execute.
            _isHydratingSession = true;
            try
            {
                _session.SetSession(new LoginResponseDto(
                    ticketSession.AccessToken,
                    ticketSession.ExpiresAtUtc.Value,
                    ticketSession.MustChangePassword,
                    ticketSession.User));
            }
            finally
            {
                _isHydratingSession = false;
            }

            return ticketSession;
        }

        return AuthSessionState.Anonymous;
    }

    private void OnSessionChanged()
    {
        if (!_isHydratingSession)
        {
            NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
        }
    }

    public void Dispose() => _session.SessionChanged -= OnSessionChanged;
}
