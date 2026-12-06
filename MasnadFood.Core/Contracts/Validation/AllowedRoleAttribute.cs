using System.ComponentModel.DataAnnotations;
using MasnadFood.Core.Constants;

namespace MasnadFood.Core.Contracts.Validation;

/// <summary>
/// Validates that an account role matches an approved built-in role name (<c>Admin</c> or <c>Employee</c>).
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field | AttributeTargets.Parameter)]
public sealed class AllowedRoleAttribute : ValidationAttribute
{
    public AllowedRoleAttribute()
        : base("The field {0} must be either 'Admin' or 'Employee'.")
    {
    }

    protected override ValidationResult? IsValid(object? value, ValidationContext validationContext)
    {
        if (value is null)
        {
            return ValidationResult.Success;
        }

        if (value is string role &&
            (string.Equals(role.Trim(), RoleNames.Admin, StringComparison.Ordinal) ||
             string.Equals(role.Trim(), RoleNames.Employee, StringComparison.Ordinal)))
        {
            return ValidationResult.Success;
        }

        return new ValidationResult(
            FormatErrorMessage(validationContext.DisplayName),
            [validationContext.MemberName ?? validationContext.DisplayName]);
    }
}
