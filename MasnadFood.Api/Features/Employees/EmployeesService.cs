using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Employees;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Employees;

public sealed class EmployeesService(
    ApplicationDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    RoleManager<ApplicationRole> roleManager,
    IAdminActorValidator adminActorValidator,
    ISameDayEligibilityService sameDayEligibilityService,
    IAuditWriter auditWriter,
    IOptions<IdentitySecurityOptions> securityOptions) : IEmployeesService
{
    private readonly IdentitySecurityOptions _securityOptions = securityOptions.Value;

    public async Task<PagedResponseDto<EmployeeSummaryDto>> GetPagedAsync(
        EmployeesQueryDto query,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var adminRoleNormalized = roleManager.NormalizeKey(RoleNames.Admin);

        var baseQuery = dbContext.Users
            .AsNoTracking()
            .Select(u => new
            {
                u.Id,
                UserName = u.UserName ?? string.Empty,
                u.FullName,
                PhoneNumber = u.PhoneNumber ?? string.Empty,
                u.Email,
                u.Gender,
                u.IsActive,
                u.MustChangePassword,
                u.CreatedAtUtc,
                IsAdmin = (
                    from ur in dbContext.UserRoles
                    join r in dbContext.Roles on ur.RoleId equals r.Id
                    where ur.UserId == u.Id && r.NormalizedName == adminRoleNormalized
                    select ur.UserId).Any()
            });

        if (query.IsActive.HasValue)
        {
            baseQuery = baseQuery.Where(x => x.IsActive == query.IsActive.Value);
        }

        if (query.MustChangePassword.HasValue)
        {
            baseQuery = baseQuery.Where(x => x.MustChangePassword == query.MustChangePassword.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Role))
        {
            var normalizedRequestedRole = query.Role.Trim();
            if (string.Equals(normalizedRequestedRole, RoleNames.Admin, StringComparison.Ordinal))
            {
                baseQuery = baseQuery.Where(x => x.IsAdmin);
            }
            else if (string.Equals(normalizedRequestedRole, RoleNames.Employee, StringComparison.Ordinal))
            {
                baseQuery = baseQuery.Where(x => !x.IsAdmin);
            }
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            baseQuery = baseQuery.Where(x =>
                x.FullName.Contains(term)
                || x.UserName.Contains(term)
                || x.PhoneNumber.Contains(term)
                || (x.Email != null && x.Email.Contains(term)));
        }

        var totalCount = await baseQuery.CountAsync(cancellationToken);

        var desc = query.SortDirection == SortDirection.Desc;
        var sortedQuery = query.SortBy.Trim().ToLowerInvariant() switch
        {
            "username" => desc
                ? baseQuery.OrderByDescending(x => x.UserName).ThenByDescending(x => x.Id)
                : baseQuery.OrderBy(x => x.UserName).ThenBy(x => x.Id),
            "createdatutc" => desc
                ? baseQuery.OrderByDescending(x => x.CreatedAtUtc).ThenByDescending(x => x.Id)
                : baseQuery.OrderBy(x => x.CreatedAtUtc).ThenBy(x => x.Id),
            _ => desc
                ? baseQuery.OrderByDescending(x => x.FullName).ThenByDescending(x => x.Id)
                : baseQuery.OrderBy(x => x.FullName).ThenBy(x => x.Id)
        };

        var rows = await sortedQuery
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(x => new EmployeeSummaryDto(
                x.Id,
                x.UserName,
                x.FullName,
                x.PhoneNumber,
                x.Email,
                x.Gender,
                x.IsAdmin ? RoleNames.Admin : RoleNames.Employee,
                x.IsActive,
                x.MustChangePassword,
                ContractValidationHelper.FromUtcDateTime(x.CreatedAtUtc)))
            .ToArray();

        return PagedResponseDto<EmployeeSummaryDto>.Create(items, query.Page, query.PageSize, totalCount);
    }

    public async Task<EmployeeDetailDto> GetByIdAsync(
        Guid employeeId,
        CancellationToken cancellationToken)
    {
        var adminRoleNormalized = roleManager.NormalizeKey(RoleNames.Admin);

        var row = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == employeeId)
            .Select(u => new
            {
                u.Id,
                UserName = u.UserName ?? string.Empty,
                u.FullName,
                PhoneNumber = u.PhoneNumber ?? string.Empty,
                u.Email,
                u.Gender,
                u.IsActive,
                u.MustChangePassword,
                u.CreatedAtUtc,
                u.UpdatedAtUtc,
                IsAdmin = (
                    from ur in dbContext.UserRoles
                    join r in dbContext.Roles on ur.RoleId equals r.Id
                    where ur.UserId == u.Id && r.NormalizedName == adminRoleNormalized
                    select ur.UserId).Any()
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            throw new ResourceNotFoundException($"Employee '{employeeId}' was not found.");
        }

        return new EmployeeDetailDto(
            row.Id,
            row.UserName,
            row.FullName,
            row.PhoneNumber,
            row.Email,
            row.Gender,
            row.IsAdmin ? RoleNames.Admin : RoleNames.Employee,
            row.IsActive,
            row.MustChangePassword,
            ContractValidationHelper.FromUtcDateTime(row.CreatedAtUtc),
            ContractValidationHelper.FromUtcDateTime(row.UpdatedAtUtc));
    }

    public async Task<EmployeeDetailDto> CreateAsync(
        Guid actorAdminId,
        CreateEmployeeRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.TemporaryPassword.Length > _securityOptions.PasswordMaxLength)
        {
            throw new AppValidationException(
                $"Temporary password exceeds the maximum accepted length of {_securityOptions.PasswordMaxLength} characters.",
                errorCode: ApiErrorCodes.AuthWeakPassword);
        }

        var trimmedUserName = request.UserName.Trim();
        var trimmedFullName = request.FullName.Trim();
        var trimmedPhone = request.PhoneNumber.Trim();
        var trimmedEmail = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        var targetRole = NormalizeRequiredRole(request.Role);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.ActiveAdminMembership,
            cancellationToken);

        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        if (!await roleManager.RoleExistsAsync(RoleNames.Admin)
            || !await roleManager.RoleExistsAsync(RoleNames.Employee))
        {
            throw new ServiceUnavailableException(
                "Required Identity roles ('Admin', 'Employee') are not initialized in the database.");
        }

        var existingUser = await userManager.FindByNameAsync(trimmedUserName);
        if (existingUser is not null)
        {
            throw new ConflictException(
                ApiErrorCodes.EmployeeUsernameExists,
                $"Username '{trimmedUserName}' is already in use.");
        }

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = trimmedUserName,
            FullName = trimmedFullName,
            PhoneNumber = trimmedPhone,
            Email = trimmedEmail,
            Gender = request.Gender,
            IsActive = true,
            MustChangePassword = true
        };

        try
        {
            var createResult = await userManager.CreateAsync(user, request.TemporaryPassword);
            if (!createResult.Succeeded)
            {
                MapIdentityFailure(createResult, "temporaryPassword", trimmedUserName);
            }

            var rolesToAssign = GetIdentityRolesForAccountRole(targetRole);
            var roleResult = await userManager.AddToRolesAsync(user, rolesToAssign);
            if (!roleResult.Succeeded)
            {
                MapIdentityFailure(roleResult, "role", trimmedUserName);
            }

            var grantedSameDayEligibility = await sameDayEligibilityService.EnsureParticipantIfOpenAsync(user, cancellationToken);

            auditWriter.StageUserEvent(
                actorAdminId,
                "EmployeeCreated",
                nameof(ApplicationUser),
                user.Id.ToString("D"),
                newValues: new
                {
                    userName = user.UserName,
                    fullName = user.FullName,
                    phoneNumber = user.PhoneNumber,
                    email = user.Email,
                    gender = user.Gender,
                    role = targetRole,
                    isActive = user.IsActive,
                    mustChangePassword = user.MustChangePassword,
                    grantedSameDayEligibility
                });

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return MapDetailDto(user, targetRole);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            throw new ConflictException(
                ApiErrorCodes.EmployeeUsernameExists,
                $"Username '{trimmedUserName}' is already in use.");
        }
    }

    public async Task<EmployeeDetailDto> UpdateAsync(
        Guid actorAdminId,
        Guid targetEmployeeId,
        UpdateEmployeeRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var trimmedUserName = request.UserName.Trim();
        var trimmedFullName = request.FullName.Trim();
        var trimmedPhone = request.PhoneNumber.Trim();
        var trimmedEmail = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim();
        var targetRole = NormalizeRequiredRole(request.Role);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.ActiveAdminMembership,
            cancellationToken);

        await AppLockHelper.AcquireUserSecurityPairLocksAsync(
            dbContext,
            actorAdminId,
            targetEmployeeId,
            targetExclusive: true,
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        var user = await userManager.FindByIdAsync(targetEmployeeId.ToString("D"));
        if (user is null)
        {
            throw new ResourceNotFoundException($"Employee '{targetEmployeeId}' was not found.");
        }

        var currentRoles = await userManager.GetRolesAsync(user);
        var currentlyAdmin = currentRoles.Contains(RoleNames.Admin, StringComparer.Ordinal);
        var currentEffectiveRole = currentlyAdmin ? RoleNames.Admin : RoleNames.Employee;
        var targetIsAdmin = string.Equals(targetRole, RoleNames.Admin, StringComparison.Ordinal);

        if (user.IsActive && currentlyAdmin && !targetIsAdmin)
        {
            var otherActiveAdmins = await CountOtherActiveAdminsAsync(user.Id, cancellationToken);
            if (otherActiveAdmins == 0)
            {
                throw new ConflictException(
                    ApiErrorCodes.LastAdminProtection,
                    "Cannot demote the last active administrator.");
            }
        }

        var normalizedNewUserName = userManager.NormalizeName(trimmedUserName);
        if (!string.Equals(user.NormalizedUserName, normalizedNewUserName, StringComparison.Ordinal))
        {
            var existingByUserName = await userManager.FindByNameAsync(trimmedUserName);
            if (existingByUserName is not null && existingByUserName.Id != user.Id)
            {
                throw new ConflictException(
                    ApiErrorCodes.EmployeeUsernameExists,
                    $"Username '{trimmedUserName}' is already in use.");
            }
        }

        var oldValues = new
        {
            userName = user.UserName,
            fullName = user.FullName,
            phoneNumber = user.PhoneNumber,
            email = user.Email,
            gender = user.Gender,
            role = currentEffectiveRole
        };

        var userNameChanged = !string.Equals(user.UserName, trimmedUserName, StringComparison.Ordinal);
        var roleChanged = !string.Equals(currentEffectiveRole, targetRole, StringComparison.Ordinal);

        user.FullName = trimmedFullName;
        user.UserName = trimmedUserName;
        user.PhoneNumber = trimmedPhone;
        user.Email = trimmedEmail;
        user.Gender = request.Gender;

        try
        {
            var updateResult = await userManager.UpdateAsync(user);
            if (!updateResult.Succeeded)
            {
                MapIdentityFailure(updateResult, "userName", trimmedUserName);
            }

            var desiredRoles = GetIdentityRolesForAccountRole(targetRole);
            var rolesToRemove = currentRoles.Except(desiredRoles, StringComparer.Ordinal).ToArray();
            var rolesToAdd = desiredRoles.Except(currentRoles, StringComparer.Ordinal).ToArray();

            if (rolesToRemove.Length > 0)
            {
                var removeResult = await userManager.RemoveFromRolesAsync(user, rolesToRemove);
                if (!removeResult.Succeeded)
                {
                    MapIdentityFailure(removeResult, "role", trimmedUserName);
                }
            }

            if (rolesToAdd.Length > 0)
            {
                var addResult = await userManager.AddToRolesAsync(user, rolesToAdd);
                if (!addResult.Succeeded)
                {
                    MapIdentityFailure(addResult, "role", trimmedUserName);
                }
            }

            var securityStampRotated = false;
            if (roleChanged || userNameChanged)
            {
                var stampResult = await userManager.UpdateSecurityStampAsync(user);
                if (!stampResult.Succeeded)
                {
                    MapIdentityFailure(stampResult, "securityStamp", trimmedUserName);
                }

                securityStampRotated = true;
            }

            auditWriter.StageUserEvent(
                actorAdminId,
                "EmployeeUpdated",
                nameof(ApplicationUser),
                user.Id.ToString("D"),
                oldValues: oldValues,
                newValues: new
                {
                    userName = user.UserName,
                    fullName = user.FullName,
                    phoneNumber = user.PhoneNumber,
                    email = user.Email,
                    gender = user.Gender,
                    role = targetRole,
                    securityStampRotated
                });

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            return MapDetailDto(user, targetRole);
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            throw new ConflictException(
                ApiErrorCodes.EmployeeUsernameExists,
                $"Username '{trimmedUserName}' is already in use.");
        }
    }

    public async Task<EmployeeDetailDto> SetStatusAsync(
        Guid actorAdminId,
        Guid targetEmployeeId,
        SetEmployeeStatusRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.ActiveAdminMembership,
            cancellationToken);

        await AppLockHelper.AcquireUserSecurityPairLocksAsync(
            dbContext,
            actorAdminId,
            targetEmployeeId,
            targetExclusive: true,
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        var user = await userManager.FindByIdAsync(targetEmployeeId.ToString("D"));
        if (user is null)
        {
            throw new ResourceNotFoundException($"Employee '{targetEmployeeId}' was not found.");
        }

        if (!request.IsActive && actorAdminId == targetEmployeeId)
        {
            throw new ConflictException(
                ApiErrorCodes.SelfDeactivationForbidden,
                "Administrators cannot deactivate their own account.");
        }

        var roles = await userManager.GetRolesAsync(user);
        var isAdmin = roles.Contains(RoleNames.Admin, StringComparer.Ordinal);
        var effectiveRole = isAdmin ? RoleNames.Admin : RoleNames.Employee;

        if (!request.IsActive && user.IsActive && isAdmin)
        {
            var otherActiveAdmins = await CountOtherActiveAdminsAsync(user.Id, cancellationToken);
            if (otherActiveAdmins == 0)
            {
                throw new ConflictException(
                    ApiErrorCodes.LastAdminProtection,
                    "Cannot deactivate the last active administrator.");
            }
        }

        var wasActive = user.IsActive;
        var grantedSameDayEligibility = false;
        var securityStampRotated = false;

        if (wasActive != request.IsActive)
        {
            user.IsActive = request.IsActive;

            if (!request.IsActive)
            {
                // Deactivation immediately rotates SecurityStamp so all active tokens are revoked.
                var stampResult = await userManager.UpdateSecurityStampAsync(user);
                if (!stampResult.Succeeded)
                {
                    MapIdentityFailure(stampResult, "isActive", user.UserName ?? string.Empty);
                }

                securityStampRotated = true;
            }
            else
            {
                var updateResult = await userManager.UpdateAsync(user);
                if (!updateResult.Succeeded)
                {
                    MapIdentityFailure(updateResult, "isActive", user.UserName ?? string.Empty);
                }

                grantedSameDayEligibility = await sameDayEligibilityService.EnsureParticipantIfOpenAsync(user, cancellationToken);
            }
        }
        else if (request.IsActive)
        {
            // Idempotent status call on already active user also ensures eligibility if session just opened.
            grantedSameDayEligibility = await sameDayEligibilityService.EnsureParticipantIfOpenAsync(user, cancellationToken);
        }

        auditWriter.StageUserEvent(
            actorAdminId,
            "EmployeeStatusChanged",
            nameof(ApplicationUser),
            user.Id.ToString("D"),
            oldValues: new { isActive = wasActive },
            newValues: new
            {
                isActive = user.IsActive,
                securityStampRotated,
                grantedSameDayEligibility
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDetailDto(user, effectiveRole);
    }

    public async Task ResetPasswordAsync(
        Guid actorAdminId,
        Guid targetEmployeeId,
        ResetEmployeePasswordRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.NewTemporaryPassword.Length > _securityOptions.PasswordMaxLength)
        {
            throw new AppValidationException(
                $"Temporary password exceeds the maximum accepted length of {_securityOptions.PasswordMaxLength} characters.",
                errorCode: ApiErrorCodes.AuthWeakPassword);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.ActiveAdminMembership,
            cancellationToken);

        await AppLockHelper.AcquireUserSecurityPairLocksAsync(
            dbContext,
            actorAdminId,
            targetEmployeeId,
            targetExclusive: true,
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        if (actorAdminId == targetEmployeeId)
        {
            throw new ConflictException(
                ApiErrorCodes.SelfPasswordResetForbidden,
                "Administrators cannot reset their own password through employee management; use /api/v1/auth/change-password.");
        }

        var user = await userManager.FindByIdAsync(targetEmployeeId.ToString("D"));
        if (user is null)
        {
            throw new ResourceNotFoundException($"Employee '{targetEmployeeId}' was not found.");
        }

        var previousMustChange = user.MustChangePassword;
        var previousStamp = user.SecurityStamp;

        var resetToken = await userManager.GeneratePasswordResetTokenAsync(user);
        var resetResult = await userManager.ResetPasswordAsync(user, resetToken, request.NewTemporaryPassword);
        if (!resetResult.Succeeded)
        {
            MapIdentityFailure(resetResult, "newTemporaryPassword", user.UserName ?? string.Empty);
        }

        user.MustChangePassword = true;
        if (string.Equals(user.SecurityStamp, previousStamp, StringComparison.Ordinal))
        {
            var stampResult = await userManager.UpdateSecurityStampAsync(user);
            if (!stampResult.Succeeded)
            {
                MapIdentityFailure(stampResult, "newTemporaryPassword", user.UserName ?? string.Empty);
            }
        }
        else
        {
            var updateResult = await userManager.UpdateAsync(user);
            if (!updateResult.Succeeded)
            {
                MapIdentityFailure(updateResult, "newTemporaryPassword", user.UserName ?? string.Empty);
            }
        }

        auditWriter.StageUserEvent(
            actorAdminId,
            "EmployeePasswordReset",
            nameof(ApplicationUser),
            user.Id.ToString("D"),
            oldValues: new { mustChangePassword = previousMustChange },
            newValues: new { mustChangePassword = true, allPriorTokensRevoked = true });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    private async Task<int> CountOtherActiveAdminsAsync(Guid excludedUserId, CancellationToken cancellationToken)
    {
        var adminRoleNormalized = roleManager.NormalizeKey(RoleNames.Admin);

        return await (
            from u in dbContext.Users
            join ur in dbContext.UserRoles on u.Id equals ur.UserId
            join r in dbContext.Roles on ur.RoleId equals r.Id
            where r.NormalizedName == adminRoleNormalized
                  && u.IsActive
                  && u.Id != excludedUserId
            select u.Id)
            .Distinct()
            .CountAsync(cancellationToken);
    }

    private static string NormalizeRequiredRole(string rawRole)
    {
        var trimmed = rawRole.Trim();
        if (string.Equals(trimmed, RoleNames.Admin, StringComparison.Ordinal))
        {
            return RoleNames.Admin;
        }

        if (string.Equals(trimmed, RoleNames.Employee, StringComparison.Ordinal))
        {
            return RoleNames.Employee;
        }

        throw new AppValidationException(
            $"Role must be '{RoleNames.Admin}' or '{RoleNames.Employee}'.",
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                ["role"] = [$"The field Role must be either '{RoleNames.Admin}' or '{RoleNames.Employee}'."]
            });
    }

    private static string[] GetIdentityRolesForAccountRole(string accountRole) =>
        string.Equals(accountRole, RoleNames.Admin, StringComparison.Ordinal)
            ? [RoleNames.Admin, RoleNames.Employee]
            : [RoleNames.Employee];

    private static EmployeeDetailDto MapDetailDto(ApplicationUser user, string effectiveRole) =>
        new(
            user.Id,
            user.UserName ?? string.Empty,
            user.FullName,
            user.PhoneNumber ?? string.Empty,
            user.Email,
            user.Gender,
            effectiveRole,
            user.IsActive,
            user.MustChangePassword,
            ContractValidationHelper.FromUtcDateTime(user.CreatedAtUtc),
            ContractValidationHelper.FromUtcDateTime(user.UpdatedAtUtc));

    private static void MapIdentityFailure(IdentityResult result, string fieldKey, string userName)
    {
        if (result.Errors.Any(e =>
                string.Equals(e.Code, "DuplicateUserName", StringComparison.Ordinal)
                || string.Equals(e.Code, "InvalidUserName", StringComparison.Ordinal)))
        {
            if (result.Errors.Any(e => string.Equals(e.Code, "DuplicateUserName", StringComparison.Ordinal)))
            {
                throw new ConflictException(
                    ApiErrorCodes.EmployeeUsernameExists,
                    $"Username '{userName}' is already in use.");
            }

            throw new AppValidationException(
                "The supplied username is invalid.",
                new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["userName"] = result.Errors.Select(e => e.Description).ToArray()
                });
        }

        if (result.Errors.Any(e => string.Equals(e.Code, "ConcurrencyFailure", StringComparison.Ordinal)))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The employee account was modified concurrently. Please reload and retry.");
        }

        var descriptions = result.Errors.Select(e => e.Description).Distinct(StringComparer.Ordinal).ToArray();
        throw new AppValidationException(
            "Password does not meet security policy requirements.",
            new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                [fieldKey] = descriptions
            },
            ApiErrorCodes.AuthWeakPassword);
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException sqlEx && (sqlEx.Number == 2601 || sqlEx.Number == 2627);
}
