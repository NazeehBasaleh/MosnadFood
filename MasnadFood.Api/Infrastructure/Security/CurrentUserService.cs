using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Constants;

namespace MasnadFood.Api.Infrastructure.Security;

/// <summary>
/// Server-authoritative representation of the currently authenticated caller,
/// derived strictly from validated JWT + live database security verification.
/// Prepared for ownership checks in future modules without trusting client payloads.
/// </summary>
public interface ICurrentUserService
{
    bool IsAuthenticated { get; }

    Guid? UserId { get; }

    bool IsAdmin { get; }

    bool IsEmployee { get; }

    bool MustChangePassword { get; }

    IReadOnlyList<string> Roles { get; }

    bool IsInRole(string role);

    Guid GetRequiredUserId();
}

public sealed class CurrentUserService(IHttpContextAccessor httpContextAccessor) : ICurrentUserService
{
    private ClaimsPrincipal? Principal => httpContextAccessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true && UserId.HasValue;

    public Guid? UserId
    {
        get
        {
            var raw = Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub)
                ?? Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(raw, out var id) && id != Guid.Empty ? id : null;
        }
    }

    public bool IsAdmin => IsInRole(RoleNames.Admin);

    public bool IsEmployee => IsInRole(RoleNames.Employee);

    public bool MustChangePassword
    {
        get
        {
            var httpContext = httpContextAccessor.HttpContext;
            if (httpContext is null)
            {
                return true;
            }

            if (httpContext.Items.TryGetValue(SecurityPolicies.VerifiedMustChangePasswordItemKey, out var value)
                && value is bool mustChange)
            {
                return mustChange;
            }

            return true; // Fail closed if server-verified state was not populated.
        }
    }

    public IReadOnlyList<string> Roles =>
        Principal?.FindAll(SecurityPolicies.RoleClaimType)
            .Concat(Principal.FindAll(ClaimTypes.Role))
            .Select(c => c.Value)
            .Distinct(StringComparer.Ordinal)
            .ToArray()
        ?? Array.Empty<string>();

    public bool IsInRole(string role) =>
        !string.IsNullOrWhiteSpace(role) &&
        Roles.Contains(role, StringComparer.Ordinal);

    public Guid GetRequiredUserId()
    {
        if (!IsAuthenticated || UserId is null || UserId == Guid.Empty)
        {
            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthUnauthorized,
                "Valid authenticated user identity is required.");
        }

        return UserId.Value;
    }
}
