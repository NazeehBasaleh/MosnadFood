using System.ComponentModel.DataAnnotations;
using System.Globalization;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.SystemSettings;
using MasnadFood.Core.Contracts.Validation;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// UI binding and validation model for <c>/admin/settings</c>.
/// Preserves explicit distinction between <c>null</c> and <c>0</c> for <see cref="AllowedBudgetExcessText"/>,
/// tracks dirty state against the last server snapshot, and holds <c>RowVersion</c> for optimistic concurrency.
/// </summary>
public sealed class SystemSettingsFormModel : IValidatableObject
{
    private const string InvalidRowVersionFallback = "";

    public string CompanyName { get; set; } = string.Empty;
    public string? RestaurantName { get; set; }
    public string? RestaurantPhone { get; set; }
    public string DailyBudgetText { get; set; } = string.Empty;
    public string? AllowedBudgetExcessText { get; set; }
    public string OpeningTimeText { get; set; } = string.Empty;
    public string ClosingTimeText { get; set; } = string.Empty;
    public string RowVersion { get; private set; } = InvalidRowVersionFallback;

    public static SystemSettingsFormModel FromDto(SystemSettingDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        return new SystemSettingsFormModel
        {
            CompanyName = dto.CompanyName,
            RestaurantName = dto.RestaurantName,
            RestaurantPhone = dto.RestaurantPhone,
            DailyBudgetText = dto.DailyBudget.ToString("0.##", CultureInfo.InvariantCulture),
            AllowedBudgetExcessText = dto.AllowedBudgetExcess.HasValue
                ? dto.AllowedBudgetExcess.Value.ToString("0.##", CultureInfo.InvariantCulture)
                : null,
            OpeningTimeText = dto.OpeningTime.HasValue
                ? dto.OpeningTime.Value.ToString("HH:mm", CultureInfo.InvariantCulture)
                : string.Empty,
            ClosingTimeText = dto.ClosingTime.ToString("HH:mm", CultureInfo.InvariantCulture),
            RowVersion = dto.RowVersion
        };
    }

    public bool HasUnsavedChanges(SystemSettingDto? baseline)
    {
        if (baseline is null)
        {
            return false;
        }

        if (!string.Equals(NormalizeRequired(CompanyName), NormalizeRequired(baseline.CompanyName), StringComparison.Ordinal) ||
            !string.Equals(NormalizeOptional(RestaurantName), NormalizeOptional(baseline.RestaurantName), StringComparison.Ordinal) ||
            !string.Equals(NormalizeOptional(RestaurantPhone), NormalizeOptional(baseline.RestaurantPhone), StringComparison.Ordinal))
        {
            return true;
        }

        if (!TryParseMoney(DailyBudgetText, out var parsedBudget) || parsedBudget != baseline.DailyBudget)
        {
            return true;
        }

        if (!TryParseOptionalMoney(AllowedBudgetExcessText, out var parsedExcess) || parsedExcess != baseline.AllowedBudgetExcess)
        {
            return true;
        }

        if (!TryParseTime(OpeningTimeText, out var parsedOpen) || baseline.OpeningTime != parsedOpen)
        {
            return true;
        }

        if (!TryParseTime(ClosingTimeText, out var parsedClose) || baseline.ClosingTime != parsedClose)
        {
            return true;
        }

        return false;
    }

    public UpdateSystemSettingRequestDto ToUpdateRequest()
    {
        if (!TryParseMoney(DailyBudgetText, out var budget) || budget <= 0m)
        {
            throw new InvalidOperationException("DailyBudget must be validated before creating update DTO.");
        }

        if (!TryParseOptionalMoney(AllowedBudgetExcessText, out var excess))
        {
            throw new InvalidOperationException("AllowedBudgetExcess must be validated before creating update DTO.");
        }

        if (!TryParseTime(OpeningTimeText, out var openingTime) || !TryParseTime(ClosingTimeText, out var closingTime))
        {
            throw new InvalidOperationException("OpeningTime and ClosingTime must be validated before creating update DTO.");
        }

        return new UpdateSystemSettingRequestDto(
            CompanyName: NormalizeRequired(CompanyName),
            RestaurantName: NormalizeOptional(RestaurantName),
            RestaurantPhone: NormalizeOptional(RestaurantPhone),
            DailyBudget: budget,
            AllowedBudgetExcess: excess,
            OpeningTime: openingTime,
            ClosingTime: closingTime,
            RowVersion: RowVersion);
    }

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var company = NormalizeRequired(CompanyName);
        if (string.IsNullOrEmpty(company))
        {
            yield return new ValidationResult("اسم الشركة مطلوب.", [nameof(CompanyName)]);
        }
        else if (company.Length > FieldLengths.CompanyNameMaxLength)
        {
            yield return new ValidationResult(
                $"اسم الشركة يجب أن لا يتجاوز {FieldLengths.CompanyNameMaxLength} حرفاً.",
                [nameof(CompanyName)]);
        }

        var restaurantName = NormalizeOptional(RestaurantName);
        if (restaurantName is not null && restaurantName.Length > FieldLengths.RestaurantNameMaxLength)
        {
            yield return new ValidationResult(
                $"اسم المطعم يجب أن لا يتجاوز {FieldLengths.RestaurantNameMaxLength} حرفاً.",
                [nameof(RestaurantName)]);
        }

        var restaurantPhone = NormalizeOptional(RestaurantPhone);
        if (restaurantPhone is not null && restaurantPhone.Length > FieldLengths.RestaurantPhoneMaxLength)
        {
            yield return new ValidationResult(
                $"هاتف المطعم يجب أن لا يتجاوز {FieldLengths.RestaurantPhoneMaxLength} حرفاً.",
                [nameof(RestaurantPhone)]);
        }

        if (!TryParseMoney(DailyBudgetText, out var dailyBudget) ||
            dailyBudget <= 0m ||
            dailyBudget > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2 ||
            !HasAtMostTwoDecimals(dailyBudget))
        {
            yield return new ValidationResult(
                "الميزانية اليومية يجب أن تكون مبلغاً صحيحاً أكبر من 0 وبحد أقصى منزلتين عشريتين.",
                [nameof(DailyBudgetText)]);
        }

        if (!TryParseOptionalMoney(AllowedBudgetExcessText, out var allowedExcess))
        {
            yield return new ValidationResult(
                "قيمة الزيادة المسموحة غير صالحة. أدخل 0 لمنع الزيادة أو اتركه فارغاً لعدم التقييد.",
                [nameof(AllowedBudgetExcessText)]);
        }
        else if (allowedExcess.HasValue &&
                 (allowedExcess.Value < 0m ||
                  allowedExcess.Value > MonetaryAmountAttribute.MaxSupportedDecimal18Scale2 ||
                  !HasAtMostTwoDecimals(allowedExcess.Value)))
        {
            yield return new ValidationResult(
                "الحد المسموح للزيادة يجب أن يكون 0 أو أكبر وبحد أقصى منزلتين عشريتين.",
                [nameof(AllowedBudgetExcessText)]);
        }

        var openValid = TryParseTime(OpeningTimeText, out var openingTime);
        if (!openValid)
        {
            yield return new ValidationResult("يرجى إدخال وقت فتح صالح.", [nameof(OpeningTimeText)]);
        }

        var closeValid = TryParseTime(ClosingTimeText, out var closingTime);
        if (!closeValid)
        {
            yield return new ValidationResult("يرجى إدخال وقت إغلاق صالح.", [nameof(ClosingTimeText)]);
        }

        if (openValid && closeValid && openingTime >= closingTime)
        {
            yield return new ValidationResult(
                "يجب أن يكون وقت الفتح أقدم من وقت الإغلاق.",
                [nameof(OpeningTimeText), nameof(ClosingTimeText)]);
        }
    }

    private static string NormalizeRequired(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool TryParseMoney(string? text, out decimal amount)
    {
        amount = 0m;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return decimal.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out amount);
    }

    private static bool TryParseOptionalMoney(string? text, out decimal? amount)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            amount = null;
            return true;
        }

        if (decimal.TryParse(text.Trim(), NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var parsed))
        {
            amount = parsed;
            return true;
        }

        amount = null;
        return false;
    }

    private static bool TryParseTime(string? text, out TimeOnly time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return TimeOnly.TryParseExact(
            text.Trim(),
            ["HH:mm", "H:mm", "HH:mm:ss", "H:mm:ss"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out time);
    }

    private static bool HasAtMostTwoDecimals(decimal value) =>
        decimal.Round(value, 2) == value;
}
