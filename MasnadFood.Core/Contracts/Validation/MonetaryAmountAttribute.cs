using System.ComponentModel.DataAnnotations;

namespace MasnadFood.Core.Contracts.Validation;

/// <summary>
/// Validates monetary amounts against SQL Server decimal(18,2) range and scale without silent rounding.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class MonetaryAmountAttribute : ValidationAttribute
{
    public const decimal MaxSupportedDecimal18Scale2 = 9_999_999_999_999_999.99m;

    public bool AllowZero { get; init; }

    public MonetaryAmountAttribute()
        : base("The field {0} must be a valid monetary amount with up to 2 decimal places.")
    {
    }

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is null)
        {
            return ValidationResult.Success;
        }

        if (value is not decimal amount)
        {
            return new ValidationResult(
                FormatErrorMessage(validationContext.DisplayName),
                [validationContext.MemberName ?? validationContext.DisplayName]);
        }

        if (AllowZero ? amount < 0m : amount <= 0m)
        {
            return new ValidationResult(
                AllowZero
                    ? $"The field {validationContext.DisplayName} must be greater than or equal to 0."
                    : $"The field {validationContext.DisplayName} must be greater than 0.",
                [validationContext.MemberName ?? validationContext.DisplayName]);
        }

        if (amount > MaxSupportedDecimal18Scale2)
        {
            return new ValidationResult(
                $"The field {validationContext.DisplayName} exceeds the maximum supported decimal(18,2) limit.",
                [validationContext.MemberName ?? validationContext.DisplayName]);
        }

        if (decimal.Round(amount, 2, MidpointRounding.ToZero) != amount)
        {
            return new ValidationResult(
                $"The field {validationContext.DisplayName} cannot contain more than 2 decimal places.",
                [validationContext.MemberName ?? validationContext.DisplayName]);
        }

        return ValidationResult.Success;
    }
}
