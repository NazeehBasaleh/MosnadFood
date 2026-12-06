using System.Data;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Auditing;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Media;
using MasnadFood.Api.Infrastructure.Persistence;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;
using MasnadFood.EF.Data;

namespace MasnadFood.Api.Features.Menu;

public interface IFoodItemsService
{
    Task<PagedResponseDto<FoodItemDto>> GetPagedAsync(
        FoodItemsQueryDto query,
        bool isAdmin,
        CancellationToken cancellationToken);

    Task<ActiveMenuResponseDto> GetActiveMenuAsync(
        CancellationToken cancellationToken);

    Task<FoodItemDto> GetByIdAsync(
        int itemId,
        bool isAdmin,
        CancellationToken cancellationToken);

    Task<FoodItemDto> CreateAsync(
        Guid actorAdminId,
        CreateFoodItemRequestDto request,
        CancellationToken cancellationToken);

    Task<FoodItemDto> UpdateAsync(
        Guid actorAdminId,
        int itemId,
        UpdateFoodItemRequestDto request,
        CancellationToken cancellationToken);

    Task<FoodItemDto> UpdatePriceAsync(
        Guid actorAdminId,
        int itemId,
        UpdateFoodItemPriceRequestDto request,
        CancellationToken cancellationToken);

    Task<FoodItemDto> SetAvailabilityAsync(
        Guid actorAdminId,
        int itemId,
        SetFoodItemAvailabilityRequestDto request,
        CancellationToken cancellationToken);

    Task<FoodItemDto> ArchiveAsync(
        Guid actorAdminId,
        int itemId,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken);

    Task<FoodItemDto> SetImageAsync(
        Guid actorAdminId,
        int itemId,
        string rowVersion,
        Stream imageStream,
        string? contentType,
        ImageCropRegion? cropRegion,
        CancellationToken cancellationToken);

    Task<FoodItemDto> RemoveImageAsync(
        Guid actorAdminId,
        int itemId,
        string rowVersion,
        CancellationToken cancellationToken);
}

public sealed class FoodItemsService(
    ApplicationDbContext dbContext,
    IAdminActorValidator adminActorValidator,
    IImageProcessingService imageProcessingService,
    IImageStorageService imageStorageService,
    IImageUrlResolver imageUrlResolver,
    IAuditWriter auditWriter) : IFoodItemsService
{
    public async Task<PagedResponseDto<FoodItemDto>> GetPagedAsync(
        FoodItemsQueryDto query,
        bool isAdmin,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var itemsQuery = dbContext.FoodItems
            .AsNoTracking()
            .Select(i => new
            {
                i.Id,
                i.FoodCategoryId,
                CategoryName = i.Category.Name,
                IsCategoryActive = i.Category.IsActive,
                i.Name,
                i.Unit,
                i.Price,
                i.IsAvailable,
                i.IsArchived,
                i.ImagePath,
                i.CreatedAtUtc,
                i.UpdatedAtUtc,
                i.RowVersion
            });

        if (!isAdmin)
        {
            // Ordinary employees only see effectively available, non-archived items in active categories.
            itemsQuery = itemsQuery.Where(i => i.IsCategoryActive && i.IsAvailable && !i.IsArchived);
        }
        else
        {
            if (!query.IncludeArchived)
            {
                itemsQuery = itemsQuery.Where(i => !i.IsArchived);
            }

            if (query.IsAvailable.HasValue)
            {
                itemsQuery = itemsQuery.Where(i => i.IsAvailable == query.IsAvailable.Value);
            }
        }

        if (query.CategoryId.HasValue)
        {
            itemsQuery = itemsQuery.Where(i => i.FoodCategoryId == query.CategoryId.Value);
        }

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var term = query.Search.Trim();
            itemsQuery = itemsQuery.Where(i => i.Name.Contains(term) || i.Unit.Contains(term) || i.CategoryName.Contains(term));
        }

        var totalCount = await itemsQuery.CountAsync(cancellationToken);

        var desc = query.SortDirection == SortDirection.Desc;
        var sorted = query.SortBy.Trim().ToLowerInvariant() switch
        {
            "price" => desc
                ? itemsQuery.OrderByDescending(i => i.Price).ThenByDescending(i => i.Id)
                : itemsQuery.OrderBy(i => i.Price).ThenBy(i => i.Id),
            "createdatutc" => desc
                ? itemsQuery.OrderByDescending(i => i.CreatedAtUtc).ThenByDescending(i => i.Id)
                : itemsQuery.OrderBy(i => i.CreatedAtUtc).ThenBy(i => i.Id),
            _ => desc
                ? itemsQuery.OrderByDescending(i => i.Name).ThenByDescending(i => i.Id)
                : itemsQuery.OrderBy(i => i.Name).ThenBy(i => i.Id)
        };

        var rows = await sorted
            .Skip((query.Page - 1) * query.PageSize)
            .Take(query.PageSize)
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(r => new FoodItemDto(
                r.Id,
                r.FoodCategoryId,
                r.CategoryName,
                r.IsCategoryActive,
                r.Name,
                r.Unit,
                r.Price,
                r.IsAvailable,
                r.IsArchived,
                ContractValidationHelper.FromUtcDateTime(r.CreatedAtUtc),
                ContractValidationHelper.FromUtcDateTime(r.UpdatedAtUtc),
                Convert.ToBase64String(r.RowVersion),
                imageUrlResolver.Resolve(r.ImagePath)))
            .ToArray();

        return PagedResponseDto<FoodItemDto>.Create(items, query.Page, query.PageSize, totalCount);
    }

    public async Task<ActiveMenuResponseDto> GetActiveMenuAsync(CancellationToken cancellationToken)
    {
        var activeRows = await dbContext.FoodItems
            .AsNoTracking()
            .Where(i => i.Category.IsActive && i.IsAvailable && !i.IsArchived)
            .Select(i => new
            {
                i.FoodCategoryId,
                CategoryName = i.Category.Name,
                CategoryImagePath = i.Category.ImagePath,
                i.Id,
                i.Name,
                i.Unit,
                i.Price,
                ItemImagePath = i.ImagePath
            })
            .OrderBy(x => x.CategoryName)
            .ThenBy(x => x.FoodCategoryId)
            .ThenBy(x => x.Name)
            .ThenBy(x => x.Id)
            .ToListAsync(cancellationToken);

        var groups = activeRows
            .GroupBy(x => new { x.FoodCategoryId, x.CategoryName, x.CategoryImagePath })
            .Select(g => new MenuCategoryGroupDto(
                g.Key.FoodCategoryId,
                g.Key.CategoryName,
                g.Select(i => new MenuFoodItemDto(
                    i.Id,
                    i.Name,
                    i.Unit,
                    i.Price,
                    imageUrlResolver.Resolve(i.ItemImagePath))).ToArray(),
                imageUrlResolver.Resolve(g.Key.CategoryImagePath)))
            .ToArray();

        return new ActiveMenuResponseDto(groups, SystemDefaults.CurrencyCode);
    }

    public async Task<FoodItemDto> GetByIdAsync(
        int itemId,
        bool isAdmin,
        CancellationToken cancellationToken)
    {
        var query = dbContext.FoodItems
            .AsNoTracking()
            .Where(i => i.Id == itemId);

        if (!isAdmin)
        {
            query = query.Where(i => i.Category.IsActive && i.IsAvailable && !i.IsArchived);
        }

        var row = await query
            .Select(i => new
            {
                i.Id,
                i.FoodCategoryId,
                CategoryName = i.Category.Name,
                IsCategoryActive = i.Category.IsActive,
                i.Name,
                i.Unit,
                i.Price,
                i.IsAvailable,
                i.IsArchived,
                i.ImagePath,
                i.CreatedAtUtc,
                i.UpdatedAtUtc,
                i.RowVersion
            })
            .SingleOrDefaultAsync(cancellationToken);

        if (row is null)
        {
            throw new ResourceNotFoundException($"Food item '{itemId}' was not found.");
        }

        return new FoodItemDto(
            row.Id,
            row.FoodCategoryId,
            row.CategoryName,
            row.IsCategoryActive,
            row.Name,
            row.Unit,
            row.Price,
            row.IsAvailable,
            row.IsArchived,
            ContractValidationHelper.FromUtcDateTime(row.CreatedAtUtc),
            ContractValidationHelper.FromUtcDateTime(row.UpdatedAtUtc),
            Convert.ToBase64String(row.RowVersion),
            imageUrlResolver.Resolve(row.ImagePath));
    }

    public async Task<FoodItemDto> CreateAsync(
        Guid actorAdminId,
        CreateFoodItemRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var normalizedName = FoodCategoriesService.NormalizeMenuName(request.Name);
        var normalizedUnit = FoodCategoriesService.NormalizeMenuName(request.Unit);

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
            .AsNoTracking()
            .Where(c => c.Id == request.FoodCategoryId)
            .Select(c => new { c.Id, c.Name, c.IsActive })
            .SingleOrDefaultAsync(cancellationToken);

        if (category is null)
        {
            throw new ResourceNotFoundException($"Food category '{request.FoodCategoryId}' was not found.");
        }

        await EnsureUniqueNonArchivedNameInCategoryAsync(request.FoodCategoryId, normalizedName, excludedItemId: null, cancellationToken);

        var item = new FoodItem
        {
            FoodCategoryId = request.FoodCategoryId,
            Name = normalizedName,
            Unit = normalizedUnit,
            Price = request.Price,
            IsAvailable = request.IsAvailable,
            IsArchived = false
        };

        dbContext.FoodItems.Add(item);
        await dbContext.SaveChangesAsync(cancellationToken);

        auditWriter.StageUserEvent(
            actorAdminId,
            "FoodItemCreated",
            nameof(FoodItem),
            item.Id.ToString(),
            newValues: new
            {
                foodCategoryId = item.FoodCategoryId,
                name = item.Name,
                unit = item.Unit,
                price = item.Price,
                isAvailable = item.IsAvailable,
                isArchived = false,
                isCategoryActive = category.IsActive
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDto(item, category.Name, category.IsActive);
    }

    public async Task<FoodItemDto> UpdateAsync(
        Guid actorAdminId,
        int itemId,
        UpdateFoodItemRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var rowVersionBytes = Convert.FromBase64String(request.RowVersion);
        var normalizedName = FoodCategoriesService.NormalizeMenuName(request.Name);
        var normalizedUnit = FoodCategoriesService.NormalizeMenuName(request.Unit);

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

        var item = await dbContext.FoodItems
            .SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken);

        if (item is null)
        {
            throw new ResourceNotFoundException($"Food item '{itemId}' was not found.");
        }

        if (item.IsArchived)
        {
            throw new ConflictException(
                ApiErrorCodes.FoodItemArchived,
                "Archived food items cannot be modified.");
        }

        if (!item.RowVersion.SequenceEqual(rowVersionBytes))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The food item was modified by another operation. Please reload and retry.");
        }

        var category = await dbContext.FoodCategories
            .AsNoTracking()
            .Where(c => c.Id == request.FoodCategoryId)
            .Select(c => new { c.Id, c.Name, c.IsActive })
            .SingleOrDefaultAsync(cancellationToken);

        if (category is null)
        {
            throw new ResourceNotFoundException($"Food category '{request.FoodCategoryId}' was not found.");
        }

        await EnsureUniqueNonArchivedNameInCategoryAsync(request.FoodCategoryId, normalizedName, excludedItemId: item.Id, cancellationToken);

        var oldValues = new
        {
            foodCategoryId = item.FoodCategoryId,
            name = item.Name,
            unit = item.Unit
        };

        dbContext.Entry(item).Property(i => i.RowVersion).OriginalValue = rowVersionBytes;

        // AD-05: General update modifies Category, Name, and Unit only; Price/IsAvailable/IsArchived are untouched.
        item.FoodCategoryId = request.FoodCategoryId;
        item.Name = normalizedName;
        item.Unit = normalizedUnit;

        auditWriter.StageUserEvent(
            actorAdminId,
            "FoodItemUpdated",
            nameof(FoodItem),
            item.Id.ToString(),
            oldValues: oldValues,
            newValues: new
            {
                foodCategoryId = item.FoodCategoryId,
                name = item.Name,
                unit = item.Unit
            });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDto(item, category.Name, category.IsActive);
    }

    public async Task<FoodItemDto> UpdatePriceAsync(
        Guid actorAdminId,
        int itemId,
        UpdateFoodItemPriceRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var rowVersionBytes = Convert.FromBase64String(request.RowVersion);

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

        var item = await dbContext.FoodItems
            .Include(i => i.Category)
            .SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken);

        if (item is null)
        {
            throw new ResourceNotFoundException($"Food item '{itemId}' was not found.");
        }

        if (item.IsArchived)
        {
            throw new ConflictException(
                ApiErrorCodes.FoodItemArchived,
                "Archived food items cannot change price.");
        }

        if (!item.RowVersion.SequenceEqual(rowVersionBytes))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The food item was modified by another operation. Please reload and retry.");
        }

        var oldPrice = item.Price;
        dbContext.Entry(item).Property(i => i.RowVersion).OriginalValue = rowVersionBytes;
        item.Price = request.NewPrice;

        auditWriter.StageUserEvent(
            actorAdminId,
            "FoodItemPriceChanged",
            nameof(FoodItem),
            item.Id.ToString(),
            oldValues: new { price = oldPrice },
            newValues: new { price = item.Price });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDto(item, item.Category.Name, item.Category.IsActive);
    }

    public async Task<FoodItemDto> SetAvailabilityAsync(
        Guid actorAdminId,
        int itemId,
        SetFoodItemAvailabilityRequestDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var rowVersionBytes = Convert.FromBase64String(request.RowVersion);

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

        var item = await dbContext.FoodItems
            .Include(i => i.Category)
            .SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken);

        if (item is null)
        {
            throw new ResourceNotFoundException($"Food item '{itemId}' was not found.");
        }

        if (item.IsArchived)
        {
            throw new ConflictException(
                ApiErrorCodes.FoodItemArchived,
                "Archived food items cannot change availability or be reactivated.");
        }

        if (!item.RowVersion.SequenceEqual(rowVersionBytes))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The food item was modified by another operation. Please reload and retry.");
        }

        var oldAvailability = item.IsAvailable;
        dbContext.Entry(item).Property(i => i.RowVersion).OriginalValue = rowVersionBytes;
        item.IsAvailable = request.IsAvailable;

        auditWriter.StageUserEvent(
            actorAdminId,
            "FoodItemAvailabilityChanged",
            nameof(FoodItem),
            item.Id.ToString(),
            oldValues: new { isAvailable = oldAvailability },
            newValues: new { isAvailable = item.IsAvailable });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDto(item, item.Category.Name, item.Category.IsActive);
    }

    public async Task<FoodItemDto> ArchiveAsync(
        Guid actorAdminId,
        int itemId,
        ConcurrencyCommandDto request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var rowVersionBytes = Convert.FromBase64String(request.RowVersion);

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

        var item = await dbContext.FoodItems
            .Include(i => i.Category)
            .SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken);

        if (item is null)
        {
            throw new ResourceNotFoundException($"Food item '{itemId}' was not found.");
        }

        if (item.IsArchived)
        {
            throw new ConflictException(
                ApiErrorCodes.FoodItemAlreadyArchived,
                "Food item is already archived.");
        }

        if (!item.RowVersion.SequenceEqual(rowVersionBytes))
        {
            throw new ConflictException(
                ApiErrorCodes.ConcurrencyConflict,
                "The food item was modified by another operation. Please reload and retry.");
        }

        var oldAvailable = item.IsAvailable;
        dbContext.Entry(item).Property(i => i.RowVersion).OriginalValue = rowVersionBytes;
        item.IsArchived = true;
        item.IsAvailable = false;

        auditWriter.StageUserEvent(
            actorAdminId,
            "FoodItemArchived",
            nameof(FoodItem),
            item.Id.ToString(),
            oldValues: new { isArchived = false, isAvailable = oldAvailable },
            newValues: new { isArchived = true, isAvailable = false });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return MapDto(item, item.Category.Name, item.Category.IsActive);
    }

    public async Task<FoodItemDto> SetImageAsync(
        Guid actorAdminId,
        int itemId,
        string rowVersion,
        Stream imageStream,
        string? contentType,
        ImageCropRegion? cropRegion,
        CancellationToken cancellationToken)
    {
        var rowVersionBytes = Convert.FromBase64String(rowVersion);

        var processed = await imageProcessingService.ValidateAndProcessAsync(
            imageStream,
            contentType,
            cropRegion,
            cancellationToken);

        var newImagePath = await imageStorageService.SaveAsync(
            ImageUploadDefaults.ItemsFolder,
            processed.Content,
            processed.FileExtension,
            cancellationToken);

        string? oldImagePath = null;
        try
        {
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

            var item = await dbContext.FoodItems
                .Include(i => i.Category)
                .SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken)
                ?? throw new ResourceNotFoundException($"Food item '{itemId}' was not found.");

            if (item.IsArchived)
            {
                throw new ConflictException(
                    ApiErrorCodes.FoodItemArchived,
                    "Archived food items cannot modify their image.");
            }

            if (!item.RowVersion.SequenceEqual(rowVersionBytes))
            {
                throw new ConflictException(
                    ApiErrorCodes.ConcurrencyConflict,
                    "The food item was modified by another operation. Please reload and retry.");
            }

            oldImagePath = item.ImagePath;
            dbContext.Entry(item).Property(i => i.RowVersion).OriginalValue = rowVersionBytes;
            item.ImagePath = newImagePath;

            auditWriter.StageUserEvent(
                actorAdminId,
                "FoodItemImageUpdated",
                nameof(FoodItem),
                item.Id.ToString(),
                oldValues: new { imagePath = oldImagePath },
                newValues: new { imagePath = newImagePath });

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(oldImagePath) &&
                !string.Equals(oldImagePath, newImagePath, StringComparison.Ordinal))
            {
                await imageStorageService.DeleteIfExistsAsync(oldImagePath, cancellationToken);
            }

            return MapDto(item, item.Category.Name, item.Category.IsActive);
        }
        catch
        {
            await imageStorageService.DeleteIfExistsAsync(newImagePath, CancellationToken.None);
            throw;
        }
    }

    public async Task<FoodItemDto> RemoveImageAsync(
        Guid actorAdminId,
        int itemId,
        string rowVersion,
        CancellationToken cancellationToken)
    {
        var rowVersionBytes = Convert.FromBase64String(rowVersion);
        string? oldImagePath;
        FoodItem item;

        await using (var transaction = await dbContext.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken))
        {
            await AppLockHelper.AcquireSharedTransactionLockAsync(
                dbContext,
                AppLockResources.UserSecurity(actorAdminId),
                cancellationToken);

            await AppLockHelper.AcquireExclusiveTransactionLockAsync(
                dbContext,
                AppLockResources.MenuCatalog,
                cancellationToken);

            await adminActorValidator.ValidateActingAdministratorInTransactionAsync(actorAdminId, cancellationToken);

            item = await dbContext.FoodItems
                .Include(i => i.Category)
                .SingleOrDefaultAsync(i => i.Id == itemId, cancellationToken)
                ?? throw new ResourceNotFoundException($"Food item '{itemId}' was not found.");

            if (item.IsArchived)
            {
                throw new ConflictException(
                    ApiErrorCodes.FoodItemArchived,
                    "Archived food items cannot remove their image.");
            }

            if (!item.RowVersion.SequenceEqual(rowVersionBytes))
            {
                throw new ConflictException(
                    ApiErrorCodes.ConcurrencyConflict,
                    "The food item was modified by another operation. Please reload and retry.");
            }

            oldImagePath = item.ImagePath;
            if (!string.IsNullOrWhiteSpace(oldImagePath))
            {
                dbContext.Entry(item).Property(i => i.RowVersion).OriginalValue = rowVersionBytes;
                item.ImagePath = null;

                auditWriter.StageUserEvent(
                    actorAdminId,
                    "FoodItemImageRemoved",
                    nameof(FoodItem),
                    item.Id.ToString(),
                    oldValues: new { imagePath = oldImagePath },
                    newValues: new { imagePath = (string?)null });

                await dbContext.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }

        if (!string.IsNullOrWhiteSpace(oldImagePath))
        {
            await imageStorageService.DeleteIfExistsAsync(oldImagePath, cancellationToken);
        }

        return MapDto(item, item.Category.Name, item.Category.IsActive);
    }

    private async Task EnsureUniqueNonArchivedNameInCategoryAsync(
        int categoryId,
        string normalizedName,
        int? excludedItemId,
        CancellationToken cancellationToken)
    {
        var query = dbContext.FoodItems
            .AsNoTracking()
            .Where(i => i.FoodCategoryId == categoryId && !i.IsArchived);

        if (excludedItemId.HasValue)
        {
            query = query.Where(i => i.Id != excludedItemId.Value);
        }

        var siblingNames = await query
            .Select(i => i.Name)
            .ToListAsync(cancellationToken);

        if (siblingNames.Any(n => string.Equals(FoodCategoriesService.NormalizeMenuName(n), normalizedName, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ConflictException(
                ApiErrorCodes.FoodItemNameExists,
                $"Food item '{normalizedName}' already exists in this category.");
        }
    }

    private FoodItemDto MapDto(FoodItem item, string categoryName, bool isCategoryActive) =>
        new(
            item.Id,
            item.FoodCategoryId,
            categoryName,
            isCategoryActive,
            item.Name,
            item.Unit,
            item.Price,
            item.IsAvailable,
            item.IsArchived,
            ContractValidationHelper.FromUtcDateTime(item.CreatedAtUtc),
            ContractValidationHelper.FromUtcDateTime(item.UpdatedAtUtc),
            Convert.ToBase64String(item.RowVersion),
            imageUrlResolver.Resolve(item.ImagePath));
}
