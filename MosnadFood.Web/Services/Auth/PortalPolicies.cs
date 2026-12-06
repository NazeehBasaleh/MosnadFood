using MasnadFood.Core.Constants;
using Microsoft.AspNetCore.Authorization;

namespace MosnadFood.Web.Services.Auth;

public static class PortalPolicies
{
    public const string Administration = "Portal.Administration";
    public const string PersonalOrdering = "Portal.PersonalOrdering";
    public const string PasswordChange = "Portal.PasswordChange";
    public const string ActiveClaim = "mosnad:active";
    public const string PasswordChangeClaim = "mosnad:must-change-password";

    public static void Configure(AuthorizationOptions options)
    {
        options.AddPolicy(PasswordChange, policy => policy
            .RequireAuthenticatedUser().RequireClaim(ActiveClaim, "true"));
        options.AddPolicy(Administration, policy => Ready(policy).RequireRole(RoleNames.Admin));
        options.AddPolicy(PersonalOrdering, policy => Ready(policy).RequireRole(RoleNames.Employee, RoleNames.Admin));
    }

    private static AuthorizationPolicyBuilder Ready(AuthorizationPolicyBuilder policy) => policy
        .RequireAuthenticatedUser().RequireClaim(ActiveClaim, "true").RequireClaim(PasswordChangeClaim, "false");
}
