using System.ComponentModel.DataAnnotations;

namespace MasnadFood.Core.Contracts.Validation;

/// <summary>
/// Validates that an integer (or non-null nullable integer) is strictly greater than or equal to 1.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class PositiveIntAttribute : ValidationAttribute
{
    public PositiveIntAttribute()
        : base("The field {0} must be a positive integer greater than or equal to 1.")
    {
    }

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is null)
        {
            return ValidationResult.Success;
        }

        if (value is int intValue && intValue >= 1)
        {
            return ValidationResult.Success;
        }

        return new ValidationResult(
            FormatErrorMessage(validationContext.DisplayName),
            [validationContext.MemberName ?? validationContext.DisplayName]);
    }
}
