using Microsoft.AspNetCore.Authorization;
using MasnadFood.Api.Infrastructure.Errors;

namespace MasnadFood.Api.Infrastructure.Security.Authorization;

public sealed class ActiveUserAuthorizationHandler(IHttpContextAccessor httpContextAccessor)
    : AuthorizationHandler<ActiveUserRequirement>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ActiveUserRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return Task.CompletedTask;
        }

        var httpContext = context.Resource as HttpContext ?? httpContextAccessor.HttpContext;
        if (httpContext is null)
        {
            return Task.CompletedTask;
        }

        // Fail closed unless JwtBearer OnTokenValidated explicitly verified live DB state.
        if (!httpContext.Items.TryGetValue(SecurityPolicies.VerifiedIsActiveItemKey, out var activeObj)
            || activeObj is not true)
        {
            context.Fail(new PolicyAuthorizationFailureReason(
                null,
                this,
                ApiErrorCodes.AuthAccountDisabled,
                "Your account is disabled. Please contact an administrator."));
            return Task.CompletedTask;
        }

        if (requirement.RequirePasswordChanged)
        {
            var mustChange = !httpContext.Items.TryGetValue(SecurityPolicies.VerifiedMustChangePasswordItemKey, out var mustObj)
                || mustObj is not bool flag
                || flag;

            if (mustChange)
            {
                context.Fail(new PolicyAuthorizationFailureReason(
                    null,
                    this,
                    ApiErrorCodes.AuthPasswordChangeRequired,
                    "You must change your temporary password before accessing this resource."));
                return Task.CompletedTask;
            }
        }

        if (requirement.AllowedRoles.Count > 0)
        {
            var hasAllowedRole = requirement.AllowedRoles.Any(context.User.IsInRole);
            if (!hasAllowedRole)
            {
                context.Fail(new PolicyAuthorizationFailureReason(
                    null,
                    this,
                    ApiErrorCodes.AuthForbiddenRole,
                    "You do not have the required role to perform this operation."));
                return Task.CompletedTask;
            }
        }

        context.Succeed(requirement);
        return Task.CompletedTask;
    }
}
