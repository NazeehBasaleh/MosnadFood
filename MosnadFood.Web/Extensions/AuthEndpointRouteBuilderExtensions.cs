using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using MosnadFood.Web.Services.Auth;

namespace MosnadFood.Web.Extensions;

public static class AuthEndpointRouteBuilderExtensions
{
    public static IEndpointRouteBuilder MapFrontendAuthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(AuthRedirectResolver.EstablishSessionEndpoint, async (
            string? code,
            HttpContext httpContext,
            IServerAuthTicketStore ticketStore) =>
        {
            if (string.IsNullOrWhiteSpace(code) ||
                !ticketStore.TryConsumeHandoff(code, out var session, out var targetLocalUrl) ||
                session.User is null)
            {
                return Results.LocalRedirect(AuthRedirectResolver.LoginRoute);
            }

            var ticketKey = ticketStore.PreRegisterSession(session);
            var principal = ticketStore.CreatePrincipal(
                session.User,
                ticketKey,
                CookieAuthenticationDefaults.AuthenticationScheme);

            await httpContext.SignInAsync(
                CookieAuthenticationDefaults.AuthenticationScheme,
                principal,
                new AuthenticationProperties
                {
                    IsPersistent = false,
                    AllowRefresh = false,
                    ExpiresUtc = session.ExpiresAtUtc
                });

            var safeTarget = AuthRedirectResolver.SanitizeLocalReturnUrl(targetLocalUrl)
                ?? AuthRedirectResolver.GetDefaultHomeRoute(session.User);

            return Results.LocalRedirect(safeTarget);
        }).AllowAnonymous();

        endpoints.MapGet(AuthRedirectResolver.SignOutSessionEndpoint, async (
            string? reason,
            HttpContext httpContext,
            IServerAuthTicketStore ticketStore) =>
        {
            var ticketKey = httpContext.User.FindFirstValue(IServerAuthTicketStore.TicketKeyClaim);
            if (!string.IsNullOrWhiteSpace(ticketKey))
            {
                ticketStore.RevokeSessionByKey(ticketKey);
            }

            await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);

            var redirectUrl = string.Equals(reason, "expired", StringComparison.OrdinalIgnoreCase)
                ? $"{AuthRedirectResolver.LoginRoute}?reason=expired"
                : AuthRedirectResolver.LoginRoute;

            return Results.LocalRedirect(redirectUrl);
        }).AllowAnonymous();

        return endpoints;
    }
}
