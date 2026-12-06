using System.ComponentModel.DataAnnotations;
using System.Globalization;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Menu;
using MasnadFood.Core.Contracts.Validation;

namespace MosnadFood.Web.Services.Admin;

public sealed class FoodCategoryEditorModel : IValidatableObject
{
    public int? CategoryId { get; init; }
    public bool IsEdit => CategoryId.HasValue;
    public string Name { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public MenuImageUploadPayload? PendingImage { get; set; }

    public static FoodCategoryEditorModel CreateNew() => new();

    public static FoodCategoryEditorModel FromDto(FoodCategoryDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new FoodCategoryEditorModel
        {
            CategoryId = dto.Id,
            Name = dto.Name,
            ImageUrl = dto.ImageUrl
        };
    }

    public CreateFoodCategoryRequestDto ToCreateRequest() => new(Name.Trim());
    public UpdateFoodCategoryRequestDto ToUpdateRequest() => new(Name.Trim());

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var trimmed = Name?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            yield return new ValidationResult("اسم التصنيف مطلوب.", [nameof(Name)]);
        }
        else if (trimmed.Length > FieldLengths.FoodCategoryNameMaxLength)
        {
            yield return new ValidationResult(
                $"اسم التصنيف يجب أن لا يتجاوز {FieldLengths.FoodCategoryNameMaxLength} حرفاً.",
                [nameof(Name)]);
        }
    }
}

public sealed class FoodItemFilterState
{
    public string? CategoryIdFilter { get; set; }
    public string? Search { get; set; }
    public string? AvailabilityFilter { get; set; }
    public bool IncludeArchived { get; set; }
    public string SortBy { get; set; } = "Name";
    public SortDirection SortDirection { get; set; } = SortDirection.Asc;
    public int Page { get; set; } = PaginationDefaults.DefaultPage;
    public int PageSize { get; set; } = 15;

    public FoodItemsQueryDto ToQueryDto() =>
        new(
            CategoryId: int.TryParse(CategoryIdFilter, CultureInfo.InvariantCulture, out var catId) && catId > 0 ? catId : null,
            Search: string.IsNullOrWhiteSpace(Search) ? null : Search.Trim(),
            IsAvailable: bool.TryParse(AvailabilityFilter, out var avail) ? avail : null,
            IncludeArchived: IncludeArchived,
            Page: Page,
            PageSize: PageSize,
            SortBy: SortBy,
            SortDirection: SortDirection);

    public void Reset()
    {
        CategoryIdFilter = null;
        Search = null;
        AvailabilityFilter = null;
        IncludeArchived = false;
        SortBy = "Name";
        SortDirection = SortDirection.Asc;
        Page = PaginationDefaults.DefaultPage;
    }
}

internal static class FoodItemFieldValidation
{
    public static IEnumerable<ValidationResult> ValidateCommonDetails(int categoryId, string? name, string? unit)
    {
        if (categoryId <= 0)
        {
            yield return new ValidationResult("يرجى اختيار التصنيف.", ["FoodCategoryId"]);
        }

        var trimmedName = name?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedName))
        {
            yield return new ValidationResult("اسم الصنف مطلوب.", ["Name"]);
        }
        else if (trimmedName.Length > FieldLengths.FoodItemNameMaxLength)
        {
            yield return new ValidationResult(
                $"اسم الصنف يجب أن لا يتجاوز {FieldLengths.FoodItemNameMaxLength} حرفاً.",
                ["Name"]);
        }

        var trimmedUnit = unit?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmedUnit))
        {
            yield return new ValidationResult("وحدة القياس أو التقديم مطلوبة.", ["Unit"]);
        }
        else if (trimmedUnit.Length > FieldLengths.FoodUnitMaxLength)
        {
            yield return new ValidationResult(
                $"الوحدة يجب أن لا تتجاوز {FieldLengths.FoodUnitMaxLength} حرفاً.",
                ["Unit"]);
        }
    }

    public static bool TryParsePositivePrice(string? text, out decimal price)
    {
        price = 0m;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return decimal.TryParse(
                   text.Trim(),
                   NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign,
                   CultureInfo.InvariantCulture,
                   out price) &&
               price > 0m &&
               price <= MonetaryAmountAttribute.MaxSupportedDecimal18Scale2 &&
               decimal.Round(price, 2) == price;
    }
}

public sealed class FoodItemCreateModel : IValidatableObject
{
    public int FoodCategoryId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public string PriceText { get; set; } = string.Empty;
    public bool IsAvailable { get; set; } = true;
    public MenuImageUploadPayload? PendingImage { get; set; }

    public CreateFoodItemRequestDto ToRequest()
    {
        if (!FoodItemFieldValidation.TryParsePositivePrice(PriceText, out var price))
        {
            throw new InvalidOperationException("PriceText must be validated before building DTO.");
        }

        return new CreateFoodItemRequestDto(
            FoodCategoryId: FoodCategoryId,
            Name: Name.Trim(),
            Unit: Unit.Trim(),
            Price: price,
            IsAvailable: IsAvailable);
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var err in FoodItemFieldValidation.ValidateCommonDetails(FoodCategoryId, Name, Unit))
        {
            yield return err;
        }

        if (!FoodItemFieldValidation.TryParsePositivePrice(PriceText, out _))
        {
            yield return new ValidationResult(
                "السعر يجب أن يكون مبلغاً أكبر من 0 وبحد أقصى منزلتين عشريتين.",
                [nameof(PriceText)]);
        }
    }
}

public sealed class FoodItemDetailsEditModel : IValidatableObject
{
    public int ItemId { get; init; }
    public int FoodCategoryId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Unit { get; set; } = string.Empty;
    public string? ImageUrl { get; set; }
    public string RowVersion { get; private set; } = string.Empty;

    public static FoodItemDetailsEditModel FromDto(FoodItemDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new FoodItemDetailsEditModel
        {
            ItemId = dto.Id,
            FoodCategoryId = dto.FoodCategoryId,
            Name = dto.Name,
            Unit = dto.Unit,
            ImageUrl = dto.ImageUrl,
            RowVersion = dto.RowVersion
        };
    }

    public void ApplyImageResult(FoodItemDto updated)
    {
        ArgumentNullException.ThrowIfNull(updated);
        ImageUrl = updated.ImageUrl;
        RowVersion = updated.RowVersion;
    }

    public UpdateFoodItemRequestDto ToRequest() =>
        new(FoodCategoryId, Name.Trim(), Unit.Trim(), RowVersion);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) =>
        FoodItemFieldValidation.ValidateCommonDetails(FoodCategoryId, Name, Unit);
}

public sealed class FoodItemPriceModel : IValidatableObject
{
    public int ItemId { get; init; }
    public string ItemName { get; init; } = string.Empty;
    public decimal CurrentPrice { get; init; }
    public string NewPriceText { get; set; } = string.Empty;
    public string RowVersion { get; private set; } = string.Empty;

    public static FoodItemPriceModel FromDto(FoodItemDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new FoodItemPriceModel
        {
            ItemId = dto.Id,
            ItemName = dto.Name,
            CurrentPrice = dto.Price,
            NewPriceText = dto.Price.ToString("0.##", CultureInfo.InvariantCulture),
            RowVersion = dto.RowVersion
        };
    }

    public UpdateFoodItemPriceRequestDto ToRequest()
    {
        if (!FoodItemFieldValidation.TryParsePositivePrice(NewPriceText, out var price))
        {
            throw new InvalidOperationException("NewPriceText must be validated before building DTO.");
        }

        return new UpdateFoodItemPriceRequestDto(price, RowVersion);
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!FoodItemFieldValidation.TryParsePositivePrice(NewPriceText, out _))
        {
            yield return new ValidationResult(
                "السعر الجديد يجب أن يكون مبلغاً أكبر من 0 وبحد أقصى منزلتين عشريتين.",
                [nameof(NewPriceText)]);
        }
    }
}
