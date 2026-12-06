using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Validation;

namespace MasnadFood.Core.Contracts.Menu;

public sealed record FoodCategoryDto(
    int Id,
    string Name,
    bool IsActive,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string? ImageUrl = null);

public sealed record CreateFoodCategoryRequestDto(
    [param: RequiredNotBlank(MaxTrimmedLength = FieldLengths.FoodCategoryNameMaxLength)] string Name);

public sealed record UpdateFoodCategoryRequestDto(
    [param: RequiredNotBlank(MaxTrimmedLength = FieldLengths.FoodCategoryNameMaxLength)] string Name);

public sealed record SetFoodCategoryStatusRequestDto(
    [property: JsonRequired] bool IsActive);

public sealed record FoodItemsQueryDto(
    [param: PositiveInt] int? CategoryId = null,
    [param: StringLength(FieldLengths.FoodItemNameMaxLength)] string? Search = null,
    bool? IsAvailable = null,
    bool IncludeArchived = false,
    [param: Range(1, int.MaxValue)] int Page = PaginationDefaults.DefaultPage,
    [param: Range(1, PaginationDefaults.MaxPageSize)] int PageSize = PaginationDefaults.DefaultPageSize,
    string SortBy = "Name",
    [param: DefinedEnum] SortDirection SortDirection = SortDirection.Asc)
    : IValidatableObject
{
    private static readonly HashSet<string> AllowedSortColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "Name",
        "Price",
        "CreatedAtUtc"
    };

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!AllowedSortColumns.Contains(SortBy))
        {
            yield return new ValidationResult(
                "SortBy must be one of: Name, Price, CreatedAtUtc.",
                [nameof(SortBy)]);
        }
    }
}

public sealed record FoodItemDto(
    int Id,
    int FoodCategoryId,
    string FoodCategoryName,
    bool IsCategoryActive,
    string Name,
    string Unit,
    decimal Price,
    bool IsAvailable,
    bool IsArchived,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    string RowVersion,
    string? ImageUrl = null);

public sealed record MenuFoodItemDto(
    int Id,
    string Name,
    string Unit,
    decimal Price,
    string? ImageUrl = null);

public sealed record MenuCategoryGroupDto(
    int CategoryId,
    string CategoryName,
    IReadOnlyList<MenuFoodItemDto> Items,
    string? ImageUrl = null);

public sealed record ActiveMenuResponseDto(
    IReadOnlyList<MenuCategoryGroupDto> Categories,
    string CurrencyCode);

public sealed record CreateFoodItemRequestDto(
    [property: JsonRequired][param: PositiveInt] int FoodCategoryId,
    [param: RequiredNotBlank(MaxTrimmedLength = FieldLengths.FoodItemNameMaxLength)] string Name,
    [param: RequiredNotBlank(MaxTrimmedLength = FieldLengths.FoodUnitMaxLength)] string Unit,
    [property: JsonRequired][param: MonetaryAmount(AllowZero = false)] decimal Price,
    bool IsAvailable = true);

public sealed record UpdateFoodItemRequestDto(
    [property: JsonRequired][param: PositiveInt] int FoodCategoryId,
    [param: RequiredNotBlank(MaxTrimmedLength = FieldLengths.FoodItemNameMaxLength)] string Name,
    [param: RequiredNotBlank(MaxTrimmedLength = FieldLengths.FoodUnitMaxLength)] string Unit,
    [param: Required(AllowEmptyStrings = false), Base64RowVersion] string RowVersion);

public sealed record UpdateFoodItemPriceRequestDto(
    [property: JsonRequired][param: MonetaryAmount(AllowZero = false)] decimal NewPrice,
    [param: Required(AllowEmptyStrings = false), Base64RowVersion] string RowVersion);

public sealed record SetFoodItemAvailabilityRequestDto(
    [property: JsonRequired] bool IsAvailable,
    [param: Required(AllowEmptyStrings = false), Base64RowVersion] string RowVersion);
