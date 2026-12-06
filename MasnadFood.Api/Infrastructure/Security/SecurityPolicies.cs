namespace MasnadFood.Api.Infrastructure.Security;

/// <summary>
/// Centralizes authorization policy names, custom JWT claim identifiers, and HttpContext security state keys.
/// </summary>
public static class SecurityPolicies
{
    public const string AllowPasswordChange = "AllowPasswordChange";
    public const string AuthenticatedActiveUser = "AuthenticatedActiveUser";
    public const string ActiveEmployee = "ActiveEmployee";
    public const string AdminOnly = "AdminOnly";

    public const string RoleClaimType = "role";
    public const string TokenVersionClaimType = "tv";

    internal const string AuthFailureStatusCodeItemKey = "__MasnadAuthFailureStatusCode";
    internal const string AuthFailureErrorCodeItemKey = "__MasnadAuthFailureErrorCode";
    internal const string AuthFailureTitleItemKey = "__MasnadAuthFailureTitle";
    internal const string AuthFailureDetailItemKey = "__MasnadAuthFailureDetail";
    internal const string VerifiedMustChangePasswordItemKey = "__MasnadVerifiedMustChangePassword";
    internal const string VerifiedIsActiveItemKey = "__MasnadVerifiedIsActive";
}
