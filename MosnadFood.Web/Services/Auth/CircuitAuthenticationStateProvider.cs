using System.Security.Claims;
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
        var token = _session.GetValidAccessToken(_timeProvider.GetUtcNow());
        if (token is not null && _session.Current.User is not null)
        {
            return _session.Current;
        }

        var ticketKey = _httpContextAccessor?.HttpContext?.User.FindFirstValue(IServerAuthTicketStore.TicketKeyClaim);
        if (!string.IsNullOrWhiteSpace(ticketKey) &&
            _ticketStore is not null &&
            _ticketStore.TryGetSession(ticketKey, out var ticketSession))
        {
            return ticketSession;
        }

        return AuthSessionState.Anonymous;
    }

    private void OnSessionChanged() => NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());

    public void Dispose() => _session.SessionChanged -= OnSessionChanged;
}
