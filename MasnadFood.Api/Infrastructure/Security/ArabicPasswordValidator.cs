using Microsoft.AspNetCore.Identity;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Entities;

namespace MasnadFood.Api.Infrastructure.Security;

/// <summary>
/// Enforces that newly created, reset, or changed Identity passwords contain no Arabic letters
/// or Arabic-Indic digits and respect the maximum length ceiling.
/// </summary>
public sealed class ArabicPasswordValidator : IPasswordValidator<ApplicationUser>
{
    public Task<IdentityResult> ValidateAsync(
        UserManager<ApplicationUser> manager,
        ApplicationUser user,
        string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return Task.FromResult(IdentityResult.Success);
        }

        if (PasswordPolicyHelper.ContainsArabicCharacters(password))
        {
            return Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "PasswordContainsArabicCharacters",
                Description = PasswordPolicyAttribute.ArabicCharactersRejectedMessage
            }));
        }

        if (password.Length > PasswordPolicyHelper.MaximumLength)
        {
            return Task.FromResult(IdentityResult.Failed(new IdentityError
            {
                Code = "PasswordTooLong",
                Description = $"Password cannot exceed {PasswordPolicyHelper.MaximumLength} characters."
            }));
        }

        return Task.FromResult(IdentityResult.Success);
    }
}
