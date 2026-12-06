using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;

namespace MosnadFood.Web.Services.Auth;

/// <summary>
/// Immutable snapshot of the authenticated session inside a single Blazor Server circuit.
/// Never stored in singletons or browser storage (<c>localStorage</c>/<c>sessionStorage</c>).
/// </summary>
public sealed record AuthSessionState(
    CurrentUserDto? User,
    string? AccessToken,
    DateTimeOffset? ExpiresAtUtc)
{
    public static AuthSessionState Anonymous { get; } = new(null, null, null);

    public bool IsAuthenticated =>
        User is not null &&
        !string.IsNullOrWhiteSpace(AccessToken) &&
        ExpiresAtUtc.HasValue;

    public bool IsExpired(DateTimeOffset utcNow, TimeSpan? clockSkew = null)
    {
        if (!IsAuthenticated || !ExpiresAtUtc.HasValue)
        {
            return true;
        }

        var skew = clockSkew ?? TimeSpan.FromSeconds(15);
        return ExpiresAtUtc.Value - skew <= utcNow;
    }

    public bool MustChangePassword => User?.MustChangePassword == true;

    public bool IsAdmin =>
        User?.Roles.Any(role => string.Equals(role, RoleNames.Admin, StringComparison.OrdinalIgnoreCase)) == true;

    public bool IsEmployee =>
        User?.Roles.Any(role => string.Equals(role, RoleNames.Employee, StringComparison.OrdinalIgnoreCase)) == true;
}
