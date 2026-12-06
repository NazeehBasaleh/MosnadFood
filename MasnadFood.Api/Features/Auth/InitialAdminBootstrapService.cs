using System.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;
using MasnadFood.Core.Enums;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Auth;

public sealed record InitialAdminBootstrapRequest(
    string UserName,
    string FullName,
    string PhoneNumber,
    Gender Gender,
    string Password,
    string ExpectedDatabaseName,
    string? Email = null);

public sealed record InitialAdminBootstrapResult(
    Guid UserId,
    string UserName,
    string DatabaseName,
    IReadOnlyList<string> Roles);

public sealed class InitialAdminBootstrapService(
    ApplicationDbContext dbContext,
    UserManager<ApplicationUser> userManager,
    RoleManager<ApplicationRole> roleManager,
    IAuditWriter auditWriter,
    IOptions<IdentitySecurityOptions> securityOptions)
{
    private readonly IdentitySecurityOptions _securityOptions = securityOptions.Value;

    public async Task<InitialAdminBootstrapResult> CreateInitialAdminAsync(
        InitialAdminBootstrapRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(request.ExpectedDatabaseName))
        {
            throw new InvalidOperationException("Target database confirmation (--confirm-database) is required.");
        }

        if (string.IsNullOrWhiteSpace(request.UserName) || request.UserName.Trim().Length > 256)
        {
            throw new ArgumentException("Valid username is required (1..256 characters).", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.FullName) || request.FullName.Trim().Length > FieldLengths.FullNameMaxLength)
        {
            throw new ArgumentException($"Full name is required (1..{FieldLengths.FullNameMaxLength} characters).", nameof(request));
        }

        if (string.IsNullOrWhiteSpace(request.PhoneNumber) || request.PhoneNumber.Trim().Length > FieldLengths.PhoneNumberMaxLength)
        {
            throw new ArgumentException($"Phone number is required (1..{FieldLengths.PhoneNumberMaxLength} characters).", nameof(request));
        }

        if (!Enum.IsDefined(request.Gender))
        {
            throw new ArgumentException("Gender must be Male or Female.", nameof(request));
        }

        if (string.IsNullOrEmpty(request.Password) ||
            request.Password.Length < _securityOptions.PasswordMinLength ||
            request.Password.Length > _securityOptions.PasswordMaxLength)
        {
            throw new ArgumentException(
                $"Password must be between {_securityOptions.PasswordMinLength} and {_securityOptions.PasswordMaxLength} characters.",
                nameof(request));
        }

        if (PasswordPolicyHelper.ContainsArabicCharacters(request.Password))
        {
            throw new ArgumentException(
                PasswordPolicyAttribute.ArabicCharactersRejectedMessage,
                nameof(request));
        }

        var connection = dbContext.Database.GetDbConnection();
        var configuredCatalog = new SqlConnectionStringBuilder(connection.ConnectionString).InitialCatalog;
        if (!string.Equals(configuredCatalog, request.ExpectedDatabaseName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Database target mismatch: configured '{configuredCatalog}' does not match expected '{request.ExpectedDatabaseName.Trim()}'.");
        }

        // Verify required Identity roles exist before mutating user state.
        if (!await roleManager.RoleExistsAsync(RoleNames.Admin)
            || !await roleManager.RoleExistsAsync(RoleNames.Employee))
        {
            throw new InvalidOperationException(
                $"Required Identity roles ('{RoleNames.Admin}', '{RoleNames.Employee}') do not exist in database '{configuredCatalog}'.");
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        // Verify live connected SQL Server database inside the transaction and acquire exclusive app lock
        // to serialize concurrent bootstrap attempts across multiple operator terminals.
        var activeDbName = await GetLiveDatabaseNameAsync(cancellationToken);
        if (!string.Equals(activeDbName, request.ExpectedDatabaseName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Live SQL Server database '{activeDbName}' does not match confirmed target '{request.ExpectedDatabaseName.Trim()}'.");
        }

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.ActiveAdminMembership,
            cancellationToken);

        var adminRoleNormalized = roleManager.NormalizeKey(RoleNames.Admin);
        var adminExists = await (
            from ur in dbContext.UserRoles
            join r in dbContext.Roles on ur.RoleId equals r.Id
            where r.NormalizedName == adminRoleNormalized
            select ur.UserId)
            .AnyAsync(cancellationToken);

        if (adminExists)
        {
            throw new InvalidOperationException(
                "An initial administrator already exists. Additional administrators must be created via authorized employee management endpoints.");
        }

        var trimmedUserName = request.UserName.Trim();
        var existingByUserName = await userManager.FindByNameAsync(trimmedUserName);
        if (existingByUserName is not null)
        {
            throw new InvalidOperationException($"Username '{trimmedUserName}' already exists.");
        }

        var adminUser = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = trimmedUserName,
            FullName = request.FullName.Trim(),
            PhoneNumber = request.PhoneNumber.Trim(),
            Email = string.IsNullOrWhiteSpace(request.Email) ? null : request.Email.Trim(),
            Gender = request.Gender,
            IsActive = true,
            MustChangePassword = true
        };

        var createResult = await userManager.CreateAsync(adminUser, request.Password);
        if (!createResult.Succeeded)
        {
            var codes = string.Join("; ", createResult.Errors.Select(e => $"{e.Code}: {e.Description}"));
            throw new InvalidOperationException($"Failed to create initial administrator account: {codes}");
        }

        string[] roles = [RoleNames.Admin, RoleNames.Employee];
        var rolesResult = await userManager.AddToRolesAsync(adminUser, roles);
        if (!rolesResult.Succeeded)
        {
            var codes = string.Join("; ", rolesResult.Errors.Select(e => $"{e.Code}: {e.Description}"));
            throw new InvalidOperationException($"Failed to assign roles to initial administrator: {codes}");
        }

        auditWriter.StageSystemEvent(
            "InitialAdministratorCreated",
            nameof(ApplicationUser),
            adminUser.Id.ToString("D"),
            newValues: new
            {
                userName = adminUser.UserName,
                roles,
                isActive = true,
                mustChangePassword = true,
                database = activeDbName
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new InitialAdminBootstrapResult(adminUser.Id, adminUser.UserName!, activeDbName, roles);
    }

    private async Task<string> GetLiveDatabaseNameAsync(CancellationToken cancellationToken)
    {
        var scalar = await dbContext.Database
            .SqlQueryRaw<string>("SELECT DB_NAME() AS [Value]")
            .SingleAsync(cancellationToken);
        return scalar;
    }
}
