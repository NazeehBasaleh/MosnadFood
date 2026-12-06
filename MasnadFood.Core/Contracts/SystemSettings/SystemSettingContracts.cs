using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Validation;

namespace MasnadFood.Core.Contracts.SystemSettings;

public sealed record SystemSettingDto(
    int Id,
    string CompanyName,
    string? RestaurantName,
    string? RestaurantPhone,
    decimal DailyBudget,
    decimal? AllowedBudgetExcess,
    TimeOnly? OpeningTime,
    TimeOnly ClosingTime,
    string TimeZoneId,
    string CurrencyCode,
    bool IsConfigured,
    DateTimeOffset UpdatedAtUtc,
    string RowVersion);

/// <summary>
/// Updates configurable global system settings. TimeZoneId (Asia/Aden) and CurrencyCode (YER)
/// are fixed system constants and are not accepted as editable fields.
/// </summary>
public sealed record UpdateSystemSettingRequestDto(
    [param: RequiredNotBlank(MaxTrimmedLength = FieldLengths.CompanyNameMaxLength)] string CompanyName,
    [param: StringLength(FieldLengths.RestaurantNameMaxLength)] string? RestaurantName,
    [param: StringLength(FieldLengths.RestaurantPhoneMaxLength)] string? RestaurantPhone,
    [property: JsonRequired][param: MonetaryAmount(AllowZero = false)] decimal DailyBudget,
    [param: MonetaryAmount(AllowZero = true)] decimal? AllowedBudgetExcess,
    [property: JsonRequired][param: SqlTimePrecision] TimeOnly OpeningTime,
    [property: JsonRequired][param: SqlTimePrecision] TimeOnly ClosingTime,
    [param: Required(AllowEmptyStrings = false), Base64RowVersion] string RowVersion)
    : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (OpeningTime >= ClosingTime)
        {
            yield return new ValidationResult(
                "OpeningTime must be strictly earlier than ClosingTime.",
                [nameof(OpeningTime), nameof(ClosingTime)]);
        }

        if (RestaurantName is not null && string.IsNullOrWhiteSpace(RestaurantName))
        {
            yield return new ValidationResult(
                "RestaurantName cannot contain only whitespace when provided.",
                [nameof(RestaurantName)]);
        }

        if (RestaurantPhone is not null && string.IsNullOrWhiteSpace(RestaurantPhone))
        {
            yield return new ValidationResult(
                "RestaurantPhone cannot contain only whitespace when provided.",
                [nameof(RestaurantPhone)]);
        }
    }
}
