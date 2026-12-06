using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.Core.Contracts.Employees;

public sealed record EmployeesQueryDto(
    [param: StringLength(200)] string? Search = null,
    bool? IsActive = null,
    [param: AllowedRole] string? Role = null,
    bool? MustChangePassword = null,
    [param: Range(1, int.MaxValue)] int Page = PaginationDefaults.DefaultPage,
    [param: Range(1, PaginationDefaults.MaxPageSize)] int PageSize = PaginationDefaults.DefaultPageSize,
    string SortBy = "FullName",
    [param: DefinedEnum] SortDirection SortDirection = SortDirection.Asc)
    : IValidatableObject
{
    private static readonly HashSet<string> AllowedSortColumns = new(StringComparer.OrdinalIgnoreCase)
    {
        "FullName",
        "UserName",
        "CreatedAtUtc"
    };

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (!AllowedSortColumns.Contains(SortBy))
        {
            yield return new ValidationResult(
                "SortBy must be one of: FullName, UserName, CreatedAtUtc.",
                [nameof(SortBy)]);
        }
    }
}

public sealed record EmployeeSummaryDto(
    Guid Id,
    string UserName,
    string FullName,
    string PhoneNumber,
    string? Email,
    Gender Gender,
    string Role,
    bool IsActive,
    bool MustChangePassword,
    DateTimeOffset CreatedAtUtc);

public sealed record EmployeeDetailDto(
    Guid Id,
    string UserName,
    string FullName,
    string PhoneNumber,
    string? Email,
    Gender Gender,
    string Role,
    bool IsActive,
    bool MustChangePassword,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

public sealed record CreateEmployeeRequestDto(
    [param: RequiredNotBlank(MaxTrimmedLength = Constants.FieldLengths.FullNameMaxLength)] string FullName,
    [param: RequiredNotBlank(MaxTrimmedLength = 256)] string UserName,
    [param: RequiredNotBlank(MaxTrimmedLength = Constants.FieldLengths.PhoneNumberMaxLength)] string PhoneNumber,
    [param: EmailAddress, StringLength(256)] string? Email,
    [property: JsonRequired][param: DefinedEnum] Gender Gender,
    [param: RequiredNotBlank, AllowedRole] string Role,
    [param: Required(AllowEmptyStrings = false), StringLength(128, MinimumLength = 1)] string TemporaryPassword);

public sealed record UpdateEmployeeRequestDto(
    [param: RequiredNotBlank(MaxTrimmedLength = Constants.FieldLengths.FullNameMaxLength)] string FullName,
    [param: RequiredNotBlank(MaxTrimmedLength = 256)] string UserName,
    [param: RequiredNotBlank(MaxTrimmedLength = Constants.FieldLengths.PhoneNumberMaxLength)] string PhoneNumber,
    [param: EmailAddress, StringLength(256)] string? Email,
    [property: JsonRequired][param: DefinedEnum] Gender Gender,
    [param: RequiredNotBlank, AllowedRole] string Role);

/// <summary>
/// Activates or deactivates an account. Under AD-06, activating an employee during an active open ordering
/// window grants same-day eligibility by creating the DailyParticipant record if needed.
/// </summary>
public sealed record SetEmployeeStatusRequestDto(
    [property: JsonRequired] bool IsActive);

public sealed record ResetEmployeePasswordRequestDto(
    [param: Required(AllowEmptyStrings = false), StringLength(128, MinimumLength = 1)] string NewTemporaryPassword);
