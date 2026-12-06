using System.ComponentModel.DataAnnotations;

namespace MasnadFood.Core.Contracts.Validation;

/// <summary>
/// Shared password policy helpers matching ASP.NET Core Identity rules across API and Blazor Web.
/// </summary>
public static class PasswordPolicyHelper
{
    public const int MinimumLength = 7;
    public const int MaximumLength = 128;

    /// <summary>
    /// Returns <c>true</c> if <paramref name="value"/> contains any Arabic script letter,
    /// diacritic, punctuation mark, or Arabic-Indic / Extended Arabic-Indic digit.
    /// </summary>
    public static bool ContainsArabicCharacters(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        foreach (var ch in value)
        {
            if (IsArabicCodePoint(ch))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsArabicCodePoint(char ch) =>
        (ch >= '\u0600' && ch <= '\u06FF') || // Arabic block (letters, diacritics, Arabic-Indic ٠-٩, Extended ۰-۹)
        (ch >= '\u0750' && ch <= '\u077F') || // Arabic Supplement
        (ch >= '\u0870' && ch <= '\u08FF') || // Arabic Extended-A / Extended-B
        (ch >= '\uFB50' && ch <= '\uFDFF') || // Arabic Presentation Forms-A
        (ch >= '\uFE70' && ch <= '\uFEFF');   // Arabic Presentation Forms-B
}

/// <summary>
/// Enforces length (7..128) and rejects Arabic letters or Arabic-Indic numerals on newly set passwords.
/// Allows numeric-only ASCII passwords (e.g., 1234567).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class PasswordPolicyAttribute : ValidationAttribute
{
    public const string ArabicCharactersRejectedMessage =
        "Password cannot contain Arabic characters or Arabic-Indic digits.";

    public string ArabicCharactersErrorMessage { get; set; } = ArabicCharactersRejectedMessage;

    public string LengthErrorMessage { get; set; } =
        $"Password must be between {PasswordPolicyHelper.MinimumLength} and {PasswordPolicyHelper.MaximumLength} characters.";

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is not string password || string.IsNullOrEmpty(password))
        {
            return ValidationResult.Success;
        }

        var memberNames = validationContext.MemberName is { Length: > 0 } name
            ? new[] { name }
            : null;

        if (PasswordPolicyHelper.ContainsArabicCharacters(password))
        {
            return new ValidationResult(
                string.IsNullOrWhiteSpace(ErrorMessage) ? ArabicCharactersErrorMessage : ErrorMessage,
                memberNames);
        }

        if (password.Length < PasswordPolicyHelper.MinimumLength ||
            password.Length > PasswordPolicyHelper.MaximumLength)
        {
            return new ValidationResult(
                string.IsNullOrWhiteSpace(ErrorMessage) ? LengthErrorMessage : ErrorMessage,
                memberNames);
        }

        return ValidationResult.Success;
    }
}
