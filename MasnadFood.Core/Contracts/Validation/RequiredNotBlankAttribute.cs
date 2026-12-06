using System.ComponentModel.DataAnnotations;

namespace MasnadFood.Core.Contracts.Validation;

/// <summary>
/// Validates that a required string is not null, empty, or composed solely of Unicode whitespace characters,
/// and optionally checks the trimmed maximum length. Do NOT apply to password fields.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class RequiredNotBlankAttribute : ValidationAttribute
{
    public int MaxTrimmedLength { get; init; }

    public RequiredNotBlankAttribute()
        : base("The field {0} is required and cannot be blank or whitespace.")
    {
    }

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is not string text || string.IsNullOrWhiteSpace(text))
        {
            return new ValidationResult(
                FormatErrorMessage(validationContext.DisplayName),
                [validationContext.MemberName ?? validationContext.DisplayName]);
        }

        if (MaxTrimmedLength > 0 && text.Trim().Length > MaxTrimmedLength)
        {
            return new ValidationResult(
                $"The field {validationContext.DisplayName} cannot exceed {MaxTrimmedLength} characters.",
                [validationContext.MemberName ?? validationContext.DisplayName]);
        }

        return ValidationResult.Success;
    }
}
