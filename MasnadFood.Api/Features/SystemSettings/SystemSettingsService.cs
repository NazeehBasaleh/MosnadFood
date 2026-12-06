using System.Data;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.SystemSettings;

public interface ISystemSettingsService
{
    Task<SystemSettingDto> GetAsync(CancellationToken cancellationToken);

    Task<SystemSettingDto> UpdateAsync(
        Guid actorAdminId,
        UpdateSystemSettingRequestDto request,
        CancellationToken cancellationToken);
}

public sealed class SystemSettingsService(
    ApplicationDbContext dbContext,
    IAdminActorValidator adminActorValidator,
    IAuditWriter auditWriter) : ISystemSettingsService
{
    // Safe upper bound below SQL Server decimal(18,2) ceiling when summing DailyBudget + AllowedBudgetExcess.
    private const decimal MaxMonetaryDecimal18_2 = 9_999_999_999_999_999.99m;

    public async Task<SystemSettingDto> GetAsync(CancellationToken cancellationToken)
    {
        var setting = await dbContext.SystemSettings
            .AsNoTracking()
            .SingleOrDefaultAsync(s => s.Id == SystemDefaults.SystemSettingId, cancellationToken);

        if (setting is null)
        {
            throw new ResourceNotFoundException(
                "System settings configuration record (Id = 1) is missing.");
        }

        return MapDto(setting);
    }

    public async Task<SystemSettingDto> UpdateAsync(
        Guid actorAdminId,
        UpdateSystemSettingRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var rowVersionBytes = Convert.FromBase64String(request.RowVersion);

        if (request.AllowedBudgetExcess.HasValue &&
            request.DailyBudget > MaxMonetaryDecimal18_2 - request.AllowedBudgetExcess.Value)
        {
            throw new AppValidationException(
                "DailyBudget plus AllowedBudgetExcess exceeds decimal(18,2) precision limits.",
                new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["allowedBudgetExcess"] = ["The combined maximum allowed total exceeds supported decimal precision."]
                });
        }

        var normalizedCompanyName = request.CompanyName.Trim();
        var normalizedRestaurantName = string.IsNullOrWhiteSpace(request.RestaurantName)
            ? null
            : request.RestaurantName.Trim();
        var normalizedRestaurantPhone = string.IsNullOrWhiteSpace(request.RestaurantPhone)
            ? null
            : request.RestaurantPhone.Trim();

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        // Enforce canonical lock hierarchy: SystemSettings (2) -> UserSecurity (3).
        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.SystemSettings,
            cancellationToken);

        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        var setting = await dbContext.SystemSettings
            .SingleOrDefaultAsync(s => s.Id == SystemDefaults.SystemSettingId, cancellationToken);

        if (setting is null)
        {
            throw new ResourceNotFoundException(
                "System settings configuration record (Id = 1) is missing.");
        }

        if (!setting.RowVersion.SequenceEqual(rowVersionBytes))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "System settings were modified by another operation. Please reload and retry.");
        }

        var oldValues = new
        {
            companyName = setting.CompanyName,
            restaurantName = setting.RestaurantName,
            restaurantPhone = setting.RestaurantPhone,
            dailyBudget = setting.DailyBudget,
            allowedBudgetExcess = setting.AllowedBudgetExcess,
            openingTime = setting.OpeningTime,
            closingTime = setting.ClosingTime,
            isConfigured = setting.IsConfigured
        };

        dbContext.Entry(setting).Property(s => s.RowVersion).OriginalValue = rowVersionBytes;

        setting.CompanyName = normalizedCompanyName;
        setting.RestaurantName = normalizedRestaurantName;
        setting.RestaurantPhone = normalizedRestaurantPhone;
        setting.DailyBudget = request.DailyBudget;
        setting.AllowedBudgetExcess = request.AllowedBudgetExcess;
        setting.OpeningTime = request.OpeningTime;
        setting.ClosingTime = request.ClosingTime;
        setting.TimeZoneId = SystemDefaults.TimeZoneId;
        setting.CurrencyCode = SystemDefaults.CurrencyCode;

        auditWriter.StageUserEvent(
            actorAdminId,
            "SystemSettingsUpdated",
            nameof(SystemSetting),
            setting.Id.ToString(),
            oldValues: oldValues,
            newValues: new
            {
                companyName = setting.CompanyName,
                restaurantName = setting.RestaurantName,
                restaurantPhone = setting.RestaurantPhone,
                dailyBudget = setting.DailyBudget,
                allowedBudgetExcess = setting.AllowedBudgetExcess,
                openingTime = setting.OpeningTime,
                closingTime = setting.ClosingTime,
                isConfigured = setting.IsConfigured
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDto(setting);
    }

    private static SystemSettingDto MapDto(SystemSetting setting) =>
        new(
            setting.Id,
            setting.CompanyName,
            setting.RestaurantName,
            setting.RestaurantPhone,
            setting.DailyBudget,
            setting.AllowedBudgetExcess,
            setting.OpeningTime,
            setting.ClosingTime,
            setting.TimeZoneId,
            setting.CurrencyCode,
            setting.IsConfigured,
            ContractValidationHelper.FromUtcDateTime(setting.UpdatedAtUtc),
            Convert.ToBase64String(setting.RowVersion));
}
