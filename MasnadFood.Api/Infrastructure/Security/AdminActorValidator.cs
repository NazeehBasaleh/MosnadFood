using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Infrastructure.Security;

public interface IAdminActorValidator
{
    Task ValidateActingAdministratorInTransactionAsync(
        Guid actorUserId,
        CancellationToken cancellationToken);
}

public interface IUserSecurityValidator
{
    Task ValidateActiveUserInTransactionAsync(
        Guid userId,
        bool requireAdminRole,
        bool requireEmployeeOrAdminRole,
        CancellationToken cancellationToken);
}

/// <summary>
/// Revalidates live account status, password-change completion, role membership, and token-version
/// fingerprint (<c>tv</c>) inside locked mutation transactions to prevent stale or concurrently revoked tokens
/// from completing sensitive administrative, authentication, or order operations.
/// </summary>
public sealed class AdminActorValidator(
    ApplicationDbContext dbContext,
    RoleManager<ApplicationRole> roleManager,
    IHttpContextAccessor httpContextAccessor,
    ITokenVersionFingerprintService fingerprintService) : IAdminActorValidator, IUserSecurityValidator
{
    public Task ValidateActingAdministratorInTransactionAsync(
        Guid actorUserId,
        CancellationToken cancellationToken) =>
        ValidateActiveUserInTransactionAsync(
            actorUserId,
            requireAdminRole: true,
            requireEmployeeOrAdminRole: false,
            cancellationToken);

    public async Task ValidateActiveUserInTransactionAsync(
        Guid userId,
        bool requireAdminRole,
        bool requireEmployeeOrAdminRole,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
        {
            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthUnauthorized,
                "Valid authenticated user identity is required.");
        }

        var adminRoleNormalized = roleManager.NormalizeKey(RoleNames.Admin);
        var employeeRoleNormalized = roleManager.NormalizeKey(RoleNames.Employee);

        var actorState = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.IsActive,
                u.MustChangePassword,
                u.SecurityStamp,
                IsAdmin = (
                    from ur in dbContext.UserRoles
                    join r in dbContext.Roles on ur.RoleId equals r.Id
                    where ur.UserId == u.Id && r.NormalizedName == adminRoleNormalized
                    select ur.UserId).Any(),
                HasOrderingRole = (
                    from ur in dbContext.UserRoles
                    join r in dbContext.Roles on ur.RoleId equals r.Id
                    where ur.UserId == u.Id
                          && (r.NormalizedName == employeeRoleNormalized || r.NormalizedName == adminRoleNormalized)
                    select ur.UserId).Any()
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (actorState is null)
        {
            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthTokenRevoked,
                "User account no longer exists.");
        }

        if (!actorState.IsActive)
        {
            throw new ForbiddenOperationException(
                ApiErrorCodes.AuthAccountDisabled,
                "Your account has been disabled.");
        }

        // Revalidate presented token-version fingerprint against the current SecurityStamp inside the lock.
        var presentedFingerprint = httpContextAccessor.HttpContext?.User
            .FindFirstValue(SecurityPolicies.TokenVersionClaimType);
        if (!string.IsNullOrWhiteSpace(presentedFingerprint)
            && !fingerprintService.VerifyFingerprint(userId, actorState.SecurityStamp, presentedFingerprint))
        {
            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthTokenRevoked,
                "Authentication token has been revoked.");
        }

        if (actorState.MustChangePassword)
        {
            throw new ForbiddenOperationException(
                ApiErrorCodes.AuthPasswordChangeRequired,
                "You must change your temporary password before performing this action.");
        }

        if (requireAdminRole && !actorState.IsAdmin)
        {
            throw new ForbiddenOperationException(
                ApiErrorCodes.AuthForbiddenRole,
                "Administrator role is required to perform this operation.");
        }

        if (requireEmployeeOrAdminRole && !actorState.HasOrderingRole)
        {
            throw new ForbiddenOperationException(
                ApiErrorCodes.AuthForbiddenRole,
                "Active employee or administrator role is required to perform this operation.");
        }
    }
}
