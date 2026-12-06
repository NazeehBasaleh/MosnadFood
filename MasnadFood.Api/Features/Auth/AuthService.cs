using System.Data;
using System.Diagnostics;
using System.Security.Claims;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Auth;

public sealed class AuthService(
    UserManager<ApplicationUser> userManager,
    ApplicationDbContext dbContext,
    IJwtTokenService jwtTokenService,
    IAuditWriter auditWriter,
    IHttpContextAccessor httpContextAccessor,
    ITokenVersionFingerprintService fingerprintService,
    IOptions<IdentitySecurityOptions> securityOptions,
    ILogger<AuthService> logger) : IAuthService
{
    private static readonly ApplicationUser TimingMitigationDummyUser = new()
    {
        Id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
        UserName = "__dummy_timing_user__",
        FullName = "Timing Mitigation Placeholder",
        Gender = Gender.Male,
        PhoneNumber = "0000000000"
    };

    // Valid ASP.NET Core Identity v3 PBKDF2-SHA512 hash used solely to equalize timing when username is missing.
    private static readonly string TimingMitigationDummyHash =
        new PasswordHasher<ApplicationUser>().HashPassword(TimingMitigationDummyUser, "Dummy!Timing#Mitigation2026");

    private readonly IdentitySecurityOptions _securityOptions = securityOptions.Value;

    public async Task<LoginResponseDto> LoginAsync(
        LoginRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (request.Password.Length > _securityOptions.PasswordMaxLength)
        {
            throw new AppValidationException(
                $"Password exceeds the maximum accepted length of {_securityOptions.PasswordMaxLength} characters.");
        }

        var normalizedInputUserName = request.UserName.Trim();
        var user = await userManager.FindByNameAsync(normalizedInputUserName);

        if (user is null)
        {
            // Equalize PBKDF2 work without leaking whether the username exists.
            _ = userManager.PasswordHasher.VerifyHashedPassword(
                TimingMitigationDummyUser,
                TimingMitigationDummyHash,
                request.Password);

            logger.LogWarning(
                "Login rejected: unrecognized account credentials. TraceId={TraceId}",
                Activity.Current?.Id ?? "none");

            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthInvalidCredentials,
                "Invalid username or password.");
        }

        // Verify password before revealing lockout or disabled status to avoid account enumeration.
        // Password is never trimmed or modified before verification.
        var passwordValid = await userManager.CheckPasswordAsync(user, request.Password);
        var isLockedOut = await userManager.IsLockedOutAsync(user);

        if (isLockedOut)
        {
            if (!passwordValid)
            {
                logger.LogWarning(
                    "Login rejected with generic error for locked account due to invalid credentials. UserId={UserId}, TraceId={TraceId}",
                    user.Id,
                    Activity.Current?.Id ?? "none");

                throw new UnauthorizedOperationException(
                    ApiErrorCodes.AuthInvalidCredentials,
                    "Invalid username or password.");
            }

            if (!user.IsActive)
            {
                logger.LogWarning(
                    "Login blocked: account is disabled. UserId={UserId}, TraceId={TraceId}",
                    user.Id,
                    Activity.Current?.Id ?? "none");

                throw new ForbiddenOperationException(
                    ApiErrorCodes.AuthAccountDisabled,
                    "Your account is disabled. Please contact an administrator.");
            }

            logger.LogWarning(
                "Login blocked: account is locked out. UserId={UserId}, TraceId={TraceId}",
                user.Id,
                Activity.Current?.Id ?? "none");

            throw new LockedOutException();
        }

        if (!passwordValid)
        {
            if (user.IsActive && userManager.SupportsUserLockout)
            {
                await userManager.AccessFailedAsync(user);
            }

            logger.LogWarning(
                "Login rejected: invalid credentials. UserId={UserId}, TraceId={TraceId}",
                user.Id,
                Activity.Current?.Id ?? "none");

            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthInvalidCredentials,
                "Invalid username or password.");
        }

        if (!user.IsActive)
        {
            logger.LogWarning(
                "Login blocked: account is disabled. UserId={UserId}, TraceId={TraceId}",
                user.Id,
                Activity.Current?.Id ?? "none");

            throw new ForbiddenOperationException(
                ApiErrorCodes.AuthAccountDisabled,
                "Your account is disabled. Please contact an administrator.");
        }

        if (user.AccessFailedCount > 0 || user.LockoutEnd is not null)
        {
            var resetResult = await userManager.ResetAccessFailedCountAsync(user);
            EnsureIdentitySucceeded(resetResult, "Failed to reset failed login attempts.");
        }

        if (string.IsNullOrWhiteSpace(user.SecurityStamp))
        {
            var stampResult = await userManager.UpdateSecurityStampAsync(user);
            EnsureIdentitySucceeded(stampResult, "Failed to initialize account security stamp.");
        }

        var roles = (await userManager.GetRolesAsync(user))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var issuedToken = jwtTokenService.IssueAccessToken(user, roles);

        auditWriter.StageUserEvent(
            user.Id,
            "UserLoggedIn",
            nameof(ApplicationUser),
            user.Id.ToString("D"),
            newValues: new
            {
                mustChangePassword = user.MustChangePassword,
                roles,
                tokenId = issuedToken.TokenId
            });

        await dbContext.SaveChangesAsync(cancellationToken);

        return new LoginResponseDto(
            issuedToken.AccessToken,
            issuedToken.ExpiresAtUtc,
            user.MustChangePassword,
            MapCurrentUser(user, roles));
    }

    public async Task<LoginResponseDto> ChangePasswordAsync(
        Guid userId,
        ChangePasswordRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (request.NewPassword.Length > _securityOptions.PasswordMaxLength)
        {
            throw new AppValidationException(
                $"New password exceeds the maximum accepted length of {_securityOptions.PasswordMaxLength} characters.",
                errorCode: ApiErrorCodes.AuthWeakPassword);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(userId),
            cancellationToken);

        var user = await userManager.FindByIdAsync(userId.ToString("D"));
        if (user is null)
        {
            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthTokenRevoked,
                "Authentication token is no longer valid.");
        }

        if (!user.IsActive)
        {
            throw new ForbiddenOperationException(
                ApiErrorCodes.AuthAccountDisabled,
                "Your account is disabled. Please contact an administrator.");
        }

        VerifyTokenVersionFingerprintInsideLock(user);

        // Do not trim or alter either password prior to Identity verification.
        var currentValid = await userManager.CheckPasswordAsync(user, request.CurrentPassword);
        if (!currentValid)
        {
            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthInvalidCurrentPassword,
                "The current password is incorrect.");
        }

        var previousMustChangePassword = user.MustChangePassword;
        var previousSecurityStamp = user.SecurityStamp;

        var changeResult = await userManager.ChangePasswordAsync(user, request.CurrentPassword, request.NewPassword);
        if (!changeResult.Succeeded)
        {
            if (changeResult.Errors.Any(e => string.Equals(e.Code, "PasswordMismatch", StringComparison.Ordinal)))
            {
                throw new UnauthorizedOperationException(
                    ApiErrorCodes.AuthInvalidCurrentPassword,
                    "The current password is incorrect.");
            }

            var passwordErrors = changeResult.Errors
                .Select(e => e.Description)
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            throw new AppValidationException(
                "The new password does not meet security policy requirements.",
                new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["newPassword"] = passwordErrors
                },
                ApiErrorCodes.AuthWeakPassword);
        }

        user.MustChangePassword = false;

        if (string.Equals(user.SecurityStamp, previousSecurityStamp, StringComparison.Ordinal))
        {
            var rotateResult = await userManager.UpdateSecurityStampAsync(user);
            EnsureIdentitySucceeded(rotateResult, "Failed to rotate security stamp during password change.");
        }
        else
        {
            var updateResult = await userManager.UpdateAsync(user);
            EnsureIdentitySucceeded(updateResult, "Failed to update password change state.");
        }

        auditWriter.StageUserEvent(
            user.Id,
            "PasswordChanged",
            nameof(ApplicationUser),
            user.Id.ToString("D"),
            oldValues: new { mustChangePassword = previousMustChangePassword },
            newValues: new { mustChangePassword = false, allPriorTokensRevoked = true });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var roles = (await userManager.GetRolesAsync(user))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        // Issue a new token strictly after the database transaction has committed.
        var issuedToken = jwtTokenService.IssueAccessToken(user, roles);

        return new LoginResponseDto(
            issuedToken.AccessToken,
            issuedToken.ExpiresAtUtc,
            user.MustChangePassword,
            MapCurrentUser(user, roles));
    }

    public async Task LogoutAsync(Guid userId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(userId),
            cancellationToken);

        var user = await userManager.FindByIdAsync(userId.ToString("D"));
        if (user is null)
        {
            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthTokenRevoked,
                "Authentication token is no longer valid.");
        }

        if (!user.IsActive)
        {
            throw new ForbiddenOperationException(
                ApiErrorCodes.AuthAccountDisabled,
                "Your account is disabled.");
        }

        VerifyTokenVersionFingerprintInsideLock(user);

        var stampResult = await userManager.UpdateSecurityStampAsync(user);
        EnsureIdentitySucceeded(stampResult, "Failed to rotate security stamp during logout.");

        auditWriter.StageUserEvent(
            user.Id,
            "UserLoggedOut",
            nameof(ApplicationUser),
            user.Id.ToString("D"),
            newValues: new { revocationScope = "AllDevices", allTokensRevoked = true });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
    }

    public async Task<CurrentUserDto> GetMeAsync(Guid userId, CancellationToken cancellationToken)
    {
        var profile = await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new
            {
                u.Id,
                u.UserName,
                u.FullName,
                u.PhoneNumber,
                u.Email,
                u.Gender,
                u.IsActive,
                u.MustChangePassword,
                Roles = (
                    from ur in dbContext.UserRoles
                    join r in dbContext.Roles on ur.RoleId equals r.Id
                    where ur.UserId == u.Id && r.Name != null
                    select r.Name!)
                    .Distinct()
                    .ToList()
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (profile is null)
        {
            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthTokenRevoked,
                "Authentication token is no longer valid.");
        }

        if (!profile.IsActive)
        {
            throw new ForbiddenOperationException(
                ApiErrorCodes.AuthAccountDisabled,
                "Your account is disabled.");
        }

        return new CurrentUserDto(
            profile.Id,
            profile.UserName ?? string.Empty,
            profile.FullName,
            profile.PhoneNumber ?? string.Empty,
            profile.Email,
            profile.Gender,
            profile.Roles,
            profile.IsActive,
            profile.MustChangePassword);
    }

    private void VerifyTokenVersionFingerprintInsideLock(ApplicationUser user)
    {
        var presentedFingerprint = httpContextAccessor.HttpContext?.User
            .FindFirstValue(SecurityPolicies.TokenVersionClaimType);
        if (!string.IsNullOrWhiteSpace(presentedFingerprint)
            && !fingerprintService.VerifyFingerprint(user.Id, user.SecurityStamp, presentedFingerprint))
        {
            throw new UnauthorizedOperationException(
                ApiErrorCodes.AuthTokenRevoked,
                "Authentication token has been revoked.");
        }
    }

    private static CurrentUserDto MapCurrentUser(ApplicationUser user, IReadOnlyList<string> roles) =>
        new(
            user.Id,
            user.UserName ?? string.Empty,
            user.FullName,
            user.PhoneNumber ?? string.Empty,
            user.Email,
            user.Gender,
            roles,
            user.IsActive,
            user.MustChangePassword);

    private static void EnsureIdentitySucceeded(IdentityResult result, string fallbackMessage)
    {
        if (result.Succeeded)
        {
            return;
        }

        var errors = string.Join("; ", result.Errors.Select(e => e.Code));
        throw new InvalidOperationException($"{fallbackMessage} ({errors})");
    }
}
