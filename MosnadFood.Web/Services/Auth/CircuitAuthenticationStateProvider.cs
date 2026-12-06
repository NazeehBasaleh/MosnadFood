using System.Security.Claims;
using Microsoft.AspNetCore.Components.Authorization;

namespace MosnadFood.Web.Services.Auth;

/// <summary>
/// Maps an API-verified server circuit session to identity without copying the JWT
/// to claims, HTML, JS, cookies or browser storage. A new circuit starts anonymous.
/// </summary>
public sealed class CircuitAuthenticationStateProvider : AuthenticationStateProvider, IDisposable
{
    private readonly IAuthSessionAccessor _session;
    private readonly TimeProvider _timeProvider;

    public CircuitAuthenticationStateProvider(IAuthSessionAccessor session, TimeProvider timeProvider)
    {
        _session = session;
        _timeProvider = timeProvider;
        _session.SessionChanged += OnSessionChanged;
    }

    public override Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        var token = _session.GetValidAccessToken(_timeProvider.GetUtcNow());
        var user = _session.Current.User;
        if (token is null || user is null || !user.IsActive)
        {
            return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity())));
        }

        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.UserId.ToString("D")),
            new(ClaimTypes.Name, user.FullName),
            new(PortalPolicies.ActiveClaim, "true"),
            new(PortalPolicies.PasswordChangeClaim, user.MustChangePassword ? "true" : "false")
        ];
        claims.AddRange(user.Roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(claims, "ApiCircuit"))));
    }

    private void OnSessionChanged() => NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());

    public void Dispose() => _session.SessionChanged -= OnSessionChanged;
}
