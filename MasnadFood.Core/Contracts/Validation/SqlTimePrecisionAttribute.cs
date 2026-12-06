using System.ComponentModel.DataAnnotations;

namespace MasnadFood.Core.Contracts.Validation;

/// <summary>
/// Validates that a <see cref="TimeOnly"/> value aligns with SQL Server <c>time(0)</c> precision
/// (whole seconds, zero fractional milliseconds/microseconds).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class SqlTimePrecisionAttribute : ValidationAttribute
{
    public SqlTimePrecisionAttribute()
        : base("The field {0} must use whole-second precision compatible with SQL time(0).")
    {
    }

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is null)
        {
            return ValidationResult.Success;
        }

        if (value is TimeOnly time && time.Ticks % TimeSpan.TicksPerSecond == 0)
        {
            return ValidationResult.Success;
        }

        return new ValidationResult(
            FormatErrorMessage(validationContext.DisplayName),
            [validationContext.MemberName ?? validationContext.DisplayName]);
    }
}
