using System.Data;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Menu;

public interface IFoodCategoriesService
{
    Task<IReadOnlyList<FoodCategoryDto>> GetAllAsync(
        bool includeInactive,
        bool isAdmin,
        CancellationToken cancellationToken);

    Task<FoodCategoryDto> CreateAsync(
        Guid actorAdminId,
        CreateFoodCategoryRequestDto request,
        CancellationToken cancellationToken);

    Task<FoodCategoryDto> UpdateAsync(
        Guid actorAdminId,
        int categoryId,
        UpdateFoodCategoryRequestDto request,
        CancellationToken cancellationToken);

    Task<FoodCategoryDto> SetStatusAsync(
        Guid actorAdminId,
        int categoryId,
        SetFoodCategoryStatusRequestDto request,
        CancellationToken cancellationToken);
}

public sealed class FoodCategoriesService(
    ApplicationDbContext dbContext,
    IAdminActorValidator adminActorValidator,
    IAuditWriter auditWriter) : IFoodCategoriesService
{
    public async Task<IReadOnlyList<FoodCategoryDto>> GetAllAsync(
        bool includeInactive,
        bool isAdmin,
        CancellationToken cancellationToken)
    {
        var query = dbContext.FoodCategories.AsNoTracking();

        // Only administrators may inspect inactive categories.
        if (!isAdmin || !includeInactive)
        {
            query = query.Where(c => c.IsActive);
        }

        var rows = await query
            .OrderBy(c => c.Name)
            .ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);

        return rows.Select(MapDto).ToArray();
    }

    public async Task<FoodCategoryDto> CreateAsync(
        Guid actorAdminId,
        CreateFoodCategoryRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalizedName = NormalizeMenuName(request.Name);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.MenuCatalog,
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        var existingNames = await dbContext.FoodCategories
            .AsNoTracking()
            .Select(c => c.Name)
            .ToListAsync(cancellationToken);

        if (existingNames.Any(n => string.Equals(NormalizeMenuName(n), normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ConflictException(
                ApiErrorCodes.CategoryNameExists,
                $"Food category '{normalizedName}' already exists.");
        }

        var category = new FoodCategory
        {
            Name = normalizedName,
            IsActive = true
        };

        dbContext.FoodCategories.Add(category);
        await dbContext.SaveChangesAsync(cancellationToken);

        auditWriter.StageUserEvent(
            actorAdminId,
            "FoodCategoryCreated",
            nameof(FoodCategory),
            category.Id.ToString(),
            newValues: new { name = category.Name, isActive = category.IsActive });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDto(category);
    }

    public async Task<FoodCategoryDto> UpdateAsync(
        Guid actorAdminId,
        int categoryId,
        UpdateFoodCategoryRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var normalizedName = NormalizeMenuName(request.Name);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.MenuCatalog,
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        var category = await dbContext.FoodCategories
            .SingleOrDefaultAsync(c => c.Id == categoryId, cancellationToken);

        if (category is null)
        {
            throw new ResourceNotFoundException($"Food category '{categoryId}' was not found.");
        }

        var otherNames = await dbContext.FoodCategories
            .AsNoTracking()
            .Where(c => c.Id != categoryId)
            .Select(c => c.Name)
            .ToListAsync(cancellationToken);

        if (otherNames.Any(n => string.Equals(NormalizeMenuName(n), normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ConflictException(
                ApiErrorCodes.CategoryNameExists,
                $"Food category '{normalizedName}' already exists.");
        }

        var oldName = category.Name;
        category.Name = normalizedName;

        auditWriter.StageUserEvent(
            actorAdminId,
            "FoodCategoryUpdated",
            nameof(FoodCategory),
            category.Id.ToString(),
            oldValues: new { name = oldName },
            newValues: new { name = category.Name });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDto(category);
    }

    public async Task<FoodCategoryDto> SetStatusAsync(
        Guid actorAdminId,
        int categoryId,
        SetFoodCategoryStatusRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        await using var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

        await AppLockHelper.AcquireSharedTransactionLockAsync(
            dbContext,
            AppLockResources.UserSecurity(actorAdminId),
            cancellationToken);

        await AppLockHelper.AcquireExclusiveTransactionLockAsync(
            dbContext,
            AppLockResources.MenuCatalog,
            cancellationToken);

        await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

        var category = await dbContext.FoodCategories
            .SingleOrDefaultAsync(c => c.Id == categoryId, cancellationToken);

        if (category is null)
        {
            throw new ResourceNotFoundException($"Food category '{categoryId}' was not found.");
        }

        var previous = category.IsActive;
        category.IsActive = request.IsActive;

        auditWriter.StageUserEvent(
            actorAdminId,
            "FoodCategoryStatusChanged",
            nameof(FoodCategory),
            category.Id.ToString(),
            oldValues: new { isActive = previous },
            newValues: new { isActive = category.IsActive });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDto(category);
    }

    internal static string NormalizeMenuName(string value) =>
        string.Join(' ', value.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static FoodCategoryDto MapDto(FoodCategory category) =>
        new(
            category.Id,
            category.Name,
            category.IsActive,
            ContractValidationHelper.FromUtcDateTime(category.CreatedAtUtc),
            ContractValidationHelper.FromUtcDateTime(category.UpdatedAtUtc));
}
