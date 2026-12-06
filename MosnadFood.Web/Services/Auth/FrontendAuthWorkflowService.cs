using System.Security.Claims;
using MasnadFood.Core.Contracts.Auth;

namespace MosnadFood.Web.Services.Auth;

public sealed class FrontendAuthWorkflowService(
    IAuthApiClient authApiClient,
    IAuthSessionAccessor sessionAccessor,
    IServerAuthTicketStore ticketStore,
    IHttpContextAccessor httpContextAccessor,
    TimeProvider timeProvider) : IAuthWorkflowService
{
    private bool _circuitVerified;
    private string? _activeTicketKey;

    public async Task<AuthActionOutcome> LoginAsync(
        LoginRequestDto request,
        string? returnUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await authApiClient.LoginAsync(request, cancellationToken);
        if (result.IsFailure || result.Value is null)
        {
            return new AuthActionOutcome(false, null, result.Error);
        }

        var loginResponse = result.Value;
        sessionAccessor.SetSession(loginResponse);
        _circuitVerified = true;

        var targetUrl = AuthRedirectResolver.ResolvePostLoginRoute(loginResponse.User, returnUrl);
        var establishUrl = CreateEstablishRedirectUrl(loginResponse, targetUrl);
        return new AuthActionOutcome(true, establishUrl, null);
    }

    public async Task<AuthActionOutcome> ChangePasswordAsync(
        ChangePasswordRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var result = await authApiClient.ChangePasswordAsync(request, cancellationToken);
        if (result.IsFailure || result.Value is null)
        {
            if (result.Error?.RequiresReauthentication == true)
            {
                RevokeLocalSession();
                return new AuthActionOutcome(false, $"{AuthRedirectResolver.SignOutSessionEndpoint}?reason=expired", result.Error);
            }

            return new AuthActionOutcome(false, null, result.Error);
        }

        var loginResponse = result.Value;
        sessionAccessor.SetSession(loginResponse);
        _circuitVerified = true;

        var targetUrl = AuthRedirectResolver.GetDefaultHomeRoute(loginResponse.User);
        var establishUrl = CreateEstablishRedirectUrl(loginResponse, targetUrl);
        return new AuthActionOutcome(true, establishUrl, null);
    }

    public async Task<string> LogoutAsync(CancellationToken cancellationToken = default)
    {
        if (!string.IsNullOrWhiteSpace(sessionAccessor.GetValidAccessToken(timeProvider.GetUtcNow())))
        {
            // Best-effort remote SecurityStamp rotation even if transient transport errors occur.
            await authApiClient.LogoutAsync(cancellationToken);
        }

        RevokeLocalSession();
        return AuthRedirectResolver.SignOutSessionEndpoint;
    }

    public async Task<bool> EnsureCircuitInitializedAsync(CancellationToken cancellationToken = default)
    {
        HydrateFromTicketStoreIfNeeded();

        if (sessionAccessor.GetValidAccessToken(timeProvider.GetUtcNow()) is null)
        {
            return false;
        }

        if (_circuitVerified)
        {
            return sessionAccessor.Current.User?.IsActive == true;
        }

        var meResult = await authApiClient.GetMeAsync(cancellationToken);
        if (meResult.IsFailure || meResult.Value is null || !meResult.Value.IsActive)
        {
            RevokeLocalSession();
            return false;
        }

        sessionAccessor.UpdateUser(meResult.Value);
        if (!string.IsNullOrWhiteSpace(_activeTicketKey))
        {
            ticketStore.UpdateSessionUser(_activeTicketKey, meResult.Value);
        }

        _circuitVerified = true;
        return true;
    }

    private string CreateEstablishRedirectUrl(LoginResponseDto loginResponse, string targetUrl)
    {
        var sessionState = new AuthSessionState(
            loginResponse.User,
            loginResponse.AccessToken,
            loginResponse.ExpiresAtUtc);

        var handoffCode = ticketStore.CreatePendingHandoff(sessionState, targetUrl);
        if (!string.IsNullOrWhiteSpace(_activeTicketKey))
        {
            ticketStore.RevokeSessionByKey(_activeTicketKey);
            _activeTicketKey = null;
        }

        return $"{AuthRedirectResolver.EstablishSessionEndpoint}?code={Uri.EscapeDataString(handoffCode)}";
    }

    private void HydrateFromTicketStoreIfNeeded()
    {
        var ticketKey = httpContextAccessor.HttpContext?.User.FindFirstValue(IServerAuthTicketStore.TicketKeyClaim);
        if (!string.IsNullOrWhiteSpace(ticketKey))
        {
            _activeTicketKey = ticketKey;
        }

        if (sessionAccessor.GetValidAccessToken(timeProvider.GetUtcNow()) is not null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_activeTicketKey) &&
            ticketStore.TryGetSession(_activeTicketKey, out var stored) &&
            stored.User is not null &&
            stored.AccessToken is not null &&
            stored.ExpiresAtUtc.HasValue)
        {
            sessionAccessor.SetSession(new LoginResponseDto(
                stored.AccessToken,
                stored.ExpiresAtUtc.Value,
                stored.MustChangePassword,
                stored.User));
        }
    }

    private void RevokeLocalSession()
    {
        var ticketKey = _activeTicketKey
            ?? httpContextAccessor.HttpContext?.User.FindFirstValue(IServerAuthTicketStore.TicketKeyClaim);

        if (!string.IsNullOrWhiteSpace(ticketKey))
        {
            ticketStore.RevokeSessionByKey(ticketKey);
        }

        _activeTicketKey = null;
        _circuitVerified = false;
        sessionAccessor.Clear();
    }
}
