using System.Security.Claims;
using MasnadFood.Core.Contracts.Auth;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace MosnadFood.Web.Services.Auth;

/// <summary>
/// Pure server-side store holding opaque cookie session keys and short-lived login handoff codes.
/// Backend JWTs never leave server memory.
/// </summary>
public interface IServerAuthTicketStore : ITicketStore
{
    public const string TicketKeyClaim = "mosnad:ticket-key";

    string CreatePendingHandoff(AuthSessionState session, string targetLocalUrl);

    bool TryConsumeHandoff(string handoffCode, out AuthSessionState session, out string targetLocalUrl);

    bool TryGetSession(string ticketKey, out AuthSessionState session);

    void UpdateSessionUser(string ticketKey, CurrentUserDto user);

    void RevokeSessionByKey(string ticketKey);

    string PreRegisterSession(AuthSessionState session);

    ClaimsPrincipal CreatePrincipal(CurrentUserDto user, string ticketKey, string authenticationScheme);
}
