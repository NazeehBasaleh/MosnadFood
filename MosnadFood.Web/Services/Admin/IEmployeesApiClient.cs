using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Employees;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client covering all six <c>api/v1/employees</c> endpoints.
/// </summary>
public interface IEmployeesApiClient
{
    Task<ApiResult<PagedResponseDto<EmployeeSummaryDto>>> GetPagedAsync(
        EmployeesQueryDto query,
        CancellationToken cancellationToken = default);

    Task<ApiResult<EmployeeDetailDto>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default);

    Task<ApiResult<EmployeeDetailDto>> CreateAsync(
        CreateEmployeeRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<EmployeeDetailDto>> UpdateAsync(
        Guid id,
        UpdateEmployeeRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult<EmployeeDetailDto>> SetStatusAsync(
        Guid id,
        SetEmployeeStatusRequestDto request,
        CancellationToken cancellationToken = default);

    Task<ApiResult> ResetPasswordAsync(
        Guid id,
        ResetEmployeePasswordRequestDto request,
        CancellationToken cancellationToken = default);
}
