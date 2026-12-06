using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using MasnadFood.Core.Contracts.Auth;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.WebUtilities;

namespace MosnadFood.Web.Services.Auth;

public sealed class InMemoryServerAuthTicketStore(TimeProvider timeProvider) : IServerAuthTicketStore
{
    private static readonly TimeSpan HandoffLifetime = TimeSpan.FromSeconds(30);

    private sealed record StoredTicket(AuthenticationTicket Ticket, AuthSessionState Session, DateTimeOffset ExpiresAtUtc);
    private sealed record PendingHandoff(AuthSessionState Session, string TargetLocalUrl, DateTimeOffset ExpiresAtUtc);

    private readonly ConcurrentDictionary<string, StoredTicket> _tickets = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PendingHandoff> _handoffs = new(StringComparer.Ordinal);

    public string CreatePendingHandoff(AuthSessionState session, string targetLocalUrl)
    {
        ArgumentNullException.ThrowIfNull(session);
        CleanupExpired();

        var code = GenerateOpaqueKey();
        var safeTarget = AuthRedirectResolver.SanitizeLocalReturnUrl(targetLocalUrl)
            ?? AuthRedirectResolver.EmployeeHomeRoute;

        _handoffs[code] = new PendingHandoff(
            session,
            safeTarget,
            timeProvider.GetUtcNow().Add(HandoffLifetime));

        return code;
    }

    public bool TryConsumeHandoff(string handoffCode, out AuthSessionState session, out string targetLocalUrl)
    {
        session = AuthSessionState.Anonymous;
        targetLocalUrl = AuthRedirectResolver.LoginRoute;

        if (string.IsNullOrWhiteSpace(handoffCode) ||
            !_handoffs.TryRemove(handoffCode.Trim(), out var pending))
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        if (pending.ExpiresAtUtc <= now || pending.Session.IsExpired(now))
        {
            return false;
        }

        session = pending.Session;
        targetLocalUrl = pending.TargetLocalUrl;
        return true;
    }

    public bool TryGetSession(string ticketKey, out AuthSessionState session)
    {
        session = AuthSessionState.Anonymous;

        if (string.IsNullOrWhiteSpace(ticketKey) ||
            !_tickets.TryGetValue(ticketKey, out var entry))
        {
            return false;
        }

        var now = timeProvider.GetUtcNow();
        if (entry.ExpiresAtUtc <= now || entry.Session.IsExpired(now))
        {
            _tickets.TryRemove(ticketKey, out _);
            return false;
        }

        session = entry.Session;
        return true;
    }

    public void UpdateSessionUser(string ticketKey, CurrentUserDto user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (string.IsNullOrWhiteSpace(ticketKey) || !_tickets.TryGetValue(ticketKey, out var existing))
        {
            return;
        }

        var updatedSession = existing.Session with { User = user };
        var updatedPrincipal = CreatePrincipal(user, ticketKey, existing.Ticket.AuthenticationScheme);
        var updatedTicket = new AuthenticationTicket(
            updatedPrincipal,
            existing.Ticket.Properties,
            existing.Ticket.AuthenticationScheme);

        _tickets.TryUpdate(ticketKey, existing with { Ticket = updatedTicket, Session = updatedSession }, existing);
    }

    public void RevokeSessionByKey(string ticketKey)
    {
        if (!string.IsNullOrWhiteSpace(ticketKey))
        {
            _tickets.TryRemove(ticketKey, out _);
        }
    }

    public string PreRegisterSession(AuthSessionState session)
    {
        ArgumentNullException.ThrowIfNull(session);
        CleanupExpired();

        var key = GenerateOpaqueKey();
        var placeholder = new ClaimsPrincipal(new ClaimsIdentity());
        var ticket = new AuthenticationTicket(placeholder, new AuthenticationProperties
        {
            ExpiresUtc = session.ExpiresAtUtc
        }, string.Empty);

        _tickets[key] = new StoredTicket(ticket, session, session.ExpiresAtUtc ?? timeProvider.GetUtcNow().AddMinutes(60));
        return key;
    }

    public Task<string> StoreAsync(AuthenticationTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        CleanupExpired();

        var existingKey = ticket.Principal.FindFirstValue(IServerAuthTicketStore.TicketKeyClaim);
        var key = string.IsNullOrWhiteSpace(existingKey) ? GenerateOpaqueKey() : existingKey;
        var expiresAt = ticket.Properties.ExpiresUtc ?? timeProvider.GetUtcNow().AddMinutes(60);

        var session = AuthSessionState.Anonymous;
        if (ticket.Properties.Items.TryGetValue("PendingSessionKey", out var pendingCode) &&
            !string.IsNullOrWhiteSpace(pendingCode) &&
            TryConsumeHandoff(pendingCode, out var pendingSession, out _))
        {
            session = pendingSession;
            ticket.Properties.Items.Remove("PendingSessionKey");
        }
        else if (_tickets.TryGetValue(key, out var previous))
        {
            session = previous.Session;
        }

        _tickets[key] = new StoredTicket(ticket, session, expiresAt);
        return Task.FromResult(key);
    }

    public Task RenewAsync(string key, AuthenticationTicket ticket)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        if (string.IsNullOrWhiteSpace(key))
        {
            return Task.CompletedTask;
        }

        var expiresAt = ticket.Properties.ExpiresUtc ?? timeProvider.GetUtcNow().AddMinutes(60);
        var session = _tickets.TryGetValue(key, out var existing)
            ? existing.Session
            : AuthSessionState.Anonymous;

        _tickets[key] = new StoredTicket(ticket, session, expiresAt);
        return Task.CompletedTask;
    }

    public Task<AuthenticationTicket?> RetrieveAsync(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !_tickets.TryGetValue(key, out var entry))
        {
            return Task.FromResult<AuthenticationTicket?>(null);
        }

        var now = timeProvider.GetUtcNow();
        if (entry.ExpiresAtUtc <= now || entry.Session.IsExpired(now))
        {
            _tickets.TryRemove(key, out _);
            return Task.FromResult<AuthenticationTicket?>(null);
        }

        return Task.FromResult<AuthenticationTicket?>(entry.Ticket);
    }

    public Task RemoveAsync(string key)
    {
        RevokeSessionByKey(key);
        return Task.CompletedTask;
    }

    public ClaimsPrincipal CreatePrincipal(CurrentUserDto user, string ticketKey, string authenticationScheme)
    {
        ArgumentNullException.ThrowIfNull(user);

        List<Claim> claims =
        [
            new(ClaimTypes.NameIdentifier, user.UserId.ToString("D")),
            new(ClaimTypes.Name, user.FullName),
            new(PortalPolicies.ActiveClaim, user.IsActive ? "true" : "false"),
            new(PortalPolicies.PasswordChangeClaim, user.MustChangePassword ? "true" : "false"),
            new(IServerAuthTicketStore.TicketKeyClaim, ticketKey)
        ];

        claims.AddRange(user.Roles.Select(role => new Claim(ClaimTypes.Role, role)));
        return new ClaimsPrincipal(new ClaimsIdentity(claims, authenticationScheme));
    }

    public static string GenerateOpaqueKey() =>
        WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    private void CleanupExpired()
    {
        var now = timeProvider.GetUtcNow();
        foreach (var pair in _handoffs)
        {
            if (pair.Value.ExpiresAtUtc <= now)
            {
                _handoffs.TryRemove(pair.Key, out _);
            }
        }

        foreach (var pair in _tickets)
        {
            if (pair.Value.ExpiresAtUtc <= now || pair.Value.Session.IsExpired(now))
            {
                _tickets.TryRemove(pair.Key, out _);
            }
        }
    }
}
