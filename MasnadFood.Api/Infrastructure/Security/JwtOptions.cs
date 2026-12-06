using System.ComponentModel.DataAnnotations;
using System.Text;

namespace MasnadFood.Api.Infrastructure.Configuration;

/// <summary>
/// Strongly typed JWT issuance and validation settings bound from the "Jwt" section.
/// Secret keys must be supplied externally via User Secrets or environment variables.
/// </summary>
public sealed class JwtOptions : IValidatableObject
{
    public const string SectionName = "Jwt";
    public const int MinimumSecretBytes = 32;

    private static readonly string[] KnownWeakPlaceholders =
    [
        "change-me",
        "changeme",
        "your-secret-key",
        "supersecretkey",
        "default-secret",
        "replace-me"
    ];

    [Required(AllowEmptyStrings = false)]
    public string Issuer { get; init; } = "MasnadFood.Api";

    [Required(AllowEmptyStrings = false)]
    public string Audience { get; init; } = "MosnadFood.Web";

    [Required(AllowEmptyStrings = false)]
    public string SigningKey { get; init; } = string.Empty;

    [Required(AllowEmptyStrings = false)]
    public string TokenVersionFingerprintKey { get; init; } = string.Empty;

    [Range(5, 1440)]
    public int AccessTokenLifetimeMinutes { get; init; } = 60;

    [Range(0, 300)]
    public int ClockSkewSeconds { get; init; } = 30;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        foreach (var result in ValidateSecretKey(SigningKey, nameof(SigningKey)))
        {
            yield return result;
        }

        foreach (var result in ValidateSecretKey(TokenVersionFingerprintKey, nameof(TokenVersionFingerprintKey)))
        {
            yield return result;
        }

        if (!string.IsNullOrWhiteSpace(SigningKey)
            && !string.IsNullOrWhiteSpace(TokenVersionFingerprintKey)
            && string.Equals(SigningKey, TokenVersionFingerprintKey, StringComparison.Ordinal))
        {
            yield return new ValidationResult(
                "Jwt:TokenVersionFingerprintKey must use separate key material from Jwt:SigningKey.",
                [nameof(TokenVersionFingerprintKey)]);
        }

        if (string.IsNullOrWhiteSpace(Issuer))
        {
            yield return new ValidationResult("Jwt:Issuer cannot be blank.", [nameof(Issuer)]);
        }

        if (string.IsNullOrWhiteSpace(Audience))
        {
            yield return new ValidationResult("Jwt:Audience cannot be blank.", [nameof(Audience)]);
        }
    }

    private static IEnumerable<ValidationResult> ValidateSecretKey(string value, string propertyName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            yield break; // Handled by [Required]
        }

        var byteCount = Encoding.UTF8.GetByteCount(value);
        if (byteCount < MinimumSecretBytes)
        {
            yield return new ValidationResult(
                $"Jwt:{propertyName} must be at least {MinimumSecretBytes} UTF-8 bytes (256 bits).",
                [propertyName]);
        }

        var distinctChars = value.Distinct().Count();
        if (distinctChars < 8)
        {
            yield return new ValidationResult(
                $"Jwt:{propertyName} appears to be a weak or repeated placeholder secret.",
                [propertyName]);
        }

        if (KnownWeakPlaceholders.Any(p => value.Contains(p, StringComparison.OrdinalIgnoreCase)))
        {
            yield return new ValidationResult(
                $"Jwt:{propertyName} cannot contain a known placeholder string.",
                [propertyName]);
        }

        if (HasSequentialRun(value, runLength: 10))
        {
            yield return new ValidationResult(
                $"Jwt:{propertyName} contains a predictable sequential character run and must use cryptographically random key material.",
                [propertyName]);
        }
    }

    private static bool HasSequentialRun(string value, int runLength)
    {
        if (value.Length < runLength)
        {
            return false;
        }

        var streak = 1;
        for (var i = 1; i < value.Length; i++)
        {
            if (value[i] - value[i - 1] == 1 || value[i - 1] - value[i] == 1)
            {
                streak++;
                if (streak >= runLength)
                {
                    return true;
                }
            }
            else
            {
                streak = 1;
            }
        }

        return false;
    }
}

/// <summary>
/// Configurable ASP.NET Core Identity password complexity and lockout technical defaults.
/// </summary>
public sealed class IdentitySecurityOptions
{
    public const string SectionName = "IdentitySecurity";

    [Range(7, 128)]
    public int PasswordMinLength { get; init; } = 7;

    [Range(7, 128)]
    public int PasswordMaxLength { get; init; } = 128;

    [Range(1, 16)]
    public int RequiredUniqueChars { get; init; } = 1;

    public bool RequireDigit { get; init; } = false;

    public bool RequireLowercase { get; init; } = false;

    public bool RequireUppercase { get; init; } = false;

    public bool RequireNonAlphanumeric { get; init; } = false;

    [Range(1, 20)]
    public int MaxFailedAccessAttempts { get; init; } = 5;

    [Range(1, 86_400)]
    public int DefaultLockoutSeconds { get; init; } = 900; // 15 minutes
}
