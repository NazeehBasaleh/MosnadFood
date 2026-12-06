using System.ComponentModel.DataAnnotations;

namespace MasnadFood.Core.Contracts.Validation;

/// <summary>
/// Validates that a Base64-encoded SQL Server rowversion string decodes to exactly 8 bytes.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class Base64RowVersionAttribute : ValidationAttribute
{
    public const int ExpectedByteLength = 8;

    public Base64RowVersionAttribute()
        : base("The field {0} must be a valid Base64 rowversion encoding exactly 8 bytes.")
    {
    }

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is null)
        {
            return ValidationResult.Success;
        }

        if (value is not string encoded || string.IsNullOrWhiteSpace(encoded))
        {
            return new ValidationResult(
                FormatErrorMessage(validationContext.DisplayName),
                [validationContext.MemberName ?? validationContext.DisplayName]);
        }

        Span<byte> buffer = stackalloc byte[16];
        if (!Convert.TryFromBase64String(encoded.Trim(), buffer, out var bytesWritten) || bytesWritten != ExpectedByteLength)
        {
            return new ValidationResult(
                FormatErrorMessage(validationContext.DisplayName),
                [validationContext.MemberName ?? validationContext.DisplayName]);
        }

        return ValidationResult.Success;
    }
}
