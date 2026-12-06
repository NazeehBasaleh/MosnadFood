using Microsoft.AspNetCore.Authorization;

namespace MasnadFood.Api.Infrastructure.Security.Authorization;

/// <summary>
/// Enforces server-verified active account status, optional password-change completion,
/// and live database role membership requirements.
/// </summary>
public sealed class ActiveUserRequirement(
    bool requirePasswordChanged,
    params string[] allowedRoles) : IAuthorizationRequirement
{
    public bool RequirePasswordChanged { get; } = requirePasswordChanged;

    public IReadOnlyList<string> AllowedRoles { get; } = allowedRoles;
}

/// <summary>
/// Distinguishes structured authorization failure reasons (disabled account,
/// mandatory password change, or missing role) for RFC 9457 formatting.
/// </summary>
public sealed class PolicyAuthorizationFailureReason(
    AuthorizationFailureReason? inner,
    IAuthorizationHandler handler,
    string errorCode,
    string message)
    : AuthorizationFailureReason(handler, message)
{
    public string ErrorCode { get; } = errorCode;

    public AuthorizationFailureReason? Inner { get; } = inner;
}
