using System.ComponentModel.DataAnnotations;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Contracts.Auth;

public sealed record LoginRequestDto(
    [param: RequiredNotBlank(MaxTrimmedLength = 256)] string UserName,
    [param: Required(AllowEmptyStrings = false), StringLength(128, MinimumLength = 1)] string Password);

public sealed record CurrentUserDto(
    Guid UserId,
    string UserName,
    string FullName,
    string PhoneNumber,
    string? Email,
    Gender Gender,
    IReadOnlyList<string> Roles,
    bool IsActive,
    bool MustChangePassword);

public sealed record LoginResponseDto(
    string AccessToken,
    DateTimeOffset ExpiresAtUtc,
    bool MustChangePassword,
    CurrentUserDto User);

public sealed record ChangePasswordRequestDto(
    [param: Required(AllowEmptyStrings = false), StringLength(128, MinimumLength = 1)] string CurrentPassword,
    [param: Required(AllowEmptyStrings = false), StringLength(128, MinimumLength = 1)] string NewPassword,
    [param: Required(AllowEmptyStrings = false), StringLength(128, MinimumLength = 1)] string ConfirmNewPassword)
    : IValidatableObject
{
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!string.Equals(NewPassword, ConfirmNewPassword, StringComparison.Ordinal))
        {
            yield return new ValidationResult(
                "New password and confirmation password do not match.",
                [nameof(ConfirmNewPassword)]);
        }

        if (string.Equals(CurrentPassword, NewPassword, StringComparison.Ordinal))
        {
            yield return new ValidationResult(
                "New password must differ from current password.",
                [nameof(NewPassword)]);
        }
    }
}
