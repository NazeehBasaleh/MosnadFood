using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;

namespace MosnadFood.Web.Services.Auth;

/// <summary>
/// Computes safe local redirects after authentication and prevents open-redirect vulnerabilities.
/// </summary>
public static class AuthRedirectResolver
{
    public const string LoginRoute = "/auth/login";
    public const string ChangePasswordRoute = "/auth/change-password";
    public const string AdminHomeRoute = "/admin";
    public const string EmployeeHomeRoute = "/employee";
    public const string EstablishSessionEndpoint = "/auth/session/establish";
    public const string SignOutSessionEndpoint = "/auth/session/signout";

    public static string? SanitizeLocalReturnUrl(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
        {
            return null;
        }

        var trimmed = returnUrl.Trim();
        if (!trimmed.StartsWith('/') || trimmed.StartsWith("//", StringComparison.Ordinal) || trimmed.StartsWith("/\\", StringComparison.Ordinal))
        {
            return null;
        }

        if (trimmed.Contains('\r') || trimmed.Contains('\n'))
        {
            return null;
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out _))
        {
            return null;
        }

        if (trimmed.StartsWith("/auth/login", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("/auth/session/", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return trimmed;
    }

    public static string GetDefaultHomeRoute(CurrentUserDto user)
    {
        ArgumentNullException.ThrowIfNull(user);

        if (user.MustChangePassword)
        {
            return ChangePasswordRoute;
        }

        return user.Roles.Any(r => string.Equals(r, RoleNames.Admin, StringComparison.OrdinalIgnoreCase))
            ? AdminHomeRoute
            : EmployeeHomeRoute;
    }

    public static string ResolvePostLoginRoute(CurrentUserDto user, string? returnUrl)
    {
        ArgumentNullException.ThrowIfNull(user);

        if (user.MustChangePassword)
        {
            return ChangePasswordRoute;
        }

        var safeReturnUrl = SanitizeLocalReturnUrl(returnUrl);
        if (safeReturnUrl is not null && CanUserAccessPath(user, safeReturnUrl))
        {
            return safeReturnUrl;
        }

        return GetDefaultHomeRoute(user);
    }

    private static bool CanUserAccessPath(CurrentUserDto user, string localPath)
    {
        if (localPath.StartsWith("/admin", StringComparison.OrdinalIgnoreCase))
        {
            return user.Roles.Any(r => string.Equals(r, RoleNames.Admin, StringComparison.OrdinalIgnoreCase));
        }

        return true;
    }
}
