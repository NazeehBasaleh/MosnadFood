using System.ComponentModel.DataAnnotations;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Employees;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MosnadFood.Web.Services.Admin;

public sealed class EmployeeFilterState
{
    public string? Search { get; set; }
    public string? Role { get; set; }
    public string? IsActiveFilter { get; set; }
    public string? MustChangePasswordFilter { get; set; }
    public string SortBy { get; set; } = "FullName";
    public SortDirection SortDirection { get; set; } = SortDirection.Asc;
    public int Page { get; set; } = PaginationDefaults.DefaultPage;
    public int PageSize { get; set; } = 15;

    public EmployeesQueryDto ToQueryDto() =>
        new(
            Search: string.IsNullOrWhiteSpace(Search) ? null : Search.Trim(),
            IsActive: ParseNullableBool(IsActiveFilter),
            Role: string.IsNullOrWhiteSpace(Role) ? null : Role.Trim(),
            MustChangePassword: ParseNullableBool(MustChangePasswordFilter),
            Page: Page,
            PageSize: PageSize,
            SortBy: SortBy,
            SortDirection: SortDirection);

    public void Reset()
    {
        Search = null;
        Role = null;
        IsActiveFilter = null;
        MustChangePasswordFilter = null;
        SortBy = "FullName";
        SortDirection = SortDirection.Asc;
        Page = PaginationDefaults.DefaultPage;
    }

    private static bool? ParseNullableBool(string? value) =>
        bool.TryParse(value, out var parsed) ? parsed : null;
}

public sealed class EmployeeEditorModel : IValidatableObject
{
    public Guid? EmployeeId { get; init; }
    public bool IsEdit => EmployeeId.HasValue;

    public string FullName { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    public string PhoneNumber { get; set; } = string.Empty;
    public string? Email { get; set; }
    public Gender Gender { get; set; } = Gender.Male;
    public string Role { get; set; } = RoleNames.Employee;
    public string? TemporaryPassword { get; set; }

    public static EmployeeEditorModel CreateNew() => new();

    public static EmployeeEditorModel FromDetail(EmployeeDetailDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);
        return new EmployeeEditorModel
        {
            EmployeeId = dto.Id,
            FullName = dto.FullName,
            UserName = dto.UserName,
            PhoneNumber = dto.PhoneNumber,
            Email = dto.Email,
            Gender = dto.Gender,
            Role = dto.Role
        };
    }

    public CreateEmployeeRequestDto ToCreateRequest() =>
        new(
            FullName: FullName.Trim(),
            UserName: UserName.Trim(),
            PhoneNumber: PhoneNumber.Trim(),
            Email: string.IsNullOrWhiteSpace(Email) ? null : Email.Trim(),
            Gender: Gender,
            Role: Role.Trim(),
            TemporaryPassword: TemporaryPassword ?? string.Empty);

    public UpdateEmployeeRequestDto ToUpdateRequest() =>
        new(
            FullName: FullName.Trim(),
            UserName: UserName.Trim(),
            PhoneNumber: PhoneNumber.Trim(),
            Email: string.IsNullOrWhiteSpace(Email) ? null : Email.Trim(),
            Gender: Gender,
            Role: Role.Trim());

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        var fullName = FullName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(fullName))
        {
            yield return new ValidationResult("الاسم الكامل مطلوب.", [nameof(FullName)]);
        }
        else if (fullName.Length > FieldLengths.FullNameMaxLength)
        {
            yield return new ValidationResult($"الاسم الكامل يجب أن لا يتجاوز {FieldLengths.FullNameMaxLength} حرفاً.", [nameof(FullName)]);
        }

        var userName = UserName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(userName))
        {
            yield return new ValidationResult("اسم المستخدم مطلوب.", [nameof(UserName)]);
        }
        else if (userName.Length > 256)
        {
            yield return new ValidationResult("اسم المستخدم يجب أن لا يتجاوز 256 حرفاً.", [nameof(UserName)]);
        }

        var phone = PhoneNumber?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(phone))
        {
            yield return new ValidationResult("رقم الهاتف مطلوب.", [nameof(PhoneNumber)]);
        }
        else if (phone.Length > FieldLengths.PhoneNumberMaxLength)
        {
            yield return new ValidationResult($"رقم الهاتف يجب أن لا يتجاوز {FieldLengths.PhoneNumberMaxLength} حرفاً.", [nameof(PhoneNumber)]);
        }

        if (!string.IsNullOrWhiteSpace(Email))
        {
            var emailAttr = new EmailAddressAttribute();
            if (!emailAttr.IsValid(Email.Trim()) || Email.Trim().Length > 256)
            {
                yield return new ValidationResult("صيغة البريد الإلكتروني غير صالحة.", [nameof(Email)]);
            }
        }

        if (!string.Equals(Role, RoleNames.Admin, StringComparison.Ordinal) &&
            !string.Equals(Role, RoleNames.Employee, StringComparison.Ordinal))
        {
            yield return new ValidationResult("يرجى اختيار دور وظيفي صالح.", [nameof(Role)]);
        }

        if (!IsEdit)
        {
            if (string.IsNullOrEmpty(TemporaryPassword))
            {
                yield return new ValidationResult("كلمة المرور المؤقتة مطلوبة عند إنشاء الحساب.", [nameof(TemporaryPassword)]);
            }
            else if (PasswordPolicyHelper.ContainsArabicCharacters(TemporaryPassword))
            {
                yield return new ValidationResult("كلمة المرور المؤقتة يجب أن لا تحتوي على حروف أو أرقام عربية.", [nameof(TemporaryPassword)]);
            }
            else if (TemporaryPassword.Length < PasswordPolicyHelper.MinimumLength ||
                     TemporaryPassword.Length > PasswordPolicyHelper.MaximumLength)
            {
                yield return new ValidationResult("كلمة المرور المؤقتة يجب أن تكون بين 7 و128 خانة.", [nameof(TemporaryPassword)]);
            }
        }
    }
}

public sealed class ResetEmployeePasswordModel : IValidatableObject
{
    public string NewTemporaryPassword { get; set; } = string.Empty;

    public ResetEmployeePasswordRequestDto ToRequest() =>
        new(NewTemporaryPassword);

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (string.IsNullOrEmpty(NewTemporaryPassword))
        {
            yield return new ValidationResult("كلمة المرور المؤقتة الجديدة مطلوبة.", [nameof(NewTemporaryPassword)]);
        }
        else if (PasswordPolicyHelper.ContainsArabicCharacters(NewTemporaryPassword))
        {
            yield return new ValidationResult("كلمة المرور المؤقتة يجب أن لا تحتوي على حروف أو أرقام عربية.", [nameof(NewTemporaryPassword)]);
        }
        else if (NewTemporaryPassword.Length < PasswordPolicyHelper.MinimumLength ||
                 NewTemporaryPassword.Length > PasswordPolicyHelper.MaximumLength)
        {
            yield return new ValidationResult("كلمة المرور المؤقتة يجب أن تكون بين 7 و128 خانة.", [nameof(NewTemporaryPassword)]);
        }
    }
}
