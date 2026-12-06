using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Employees;

namespace MasnadFood.Api.Features.Employees;

public interface IEmployeesService
{
    Task<PagedResponseDto<EmployeeSummaryDto>> GetPagedAsync(
        EmployeesQueryDto query,
        CancellationToken cancellationToken);

    Task<EmployeeDetailDto> GetByIdAsync(
        Guid employeeId,
        CancellationToken cancellationToken);

    Task<EmployeeDetailDto> CreateAsync(
        Guid actorAdminId,
        CreateEmployeeRequestDto request,
        CancellationToken cancellationToken);

    Task<EmployeeDetailDto> UpdateAsync(
        Guid actorAdminId,
        Guid targetEmployeeId,
        UpdateEmployeeRequestDto request,
        CancellationToken cancellationToken);

    Task<EmployeeDetailDto> SetStatusAsync(
        Guid actorAdminId,
        Guid targetEmployeeId,
        SetEmployeeStatusRequestDto request,
        CancellationToken cancellationToken);

    Task ResetPasswordAsync(
        Guid actorAdminId,
        Guid targetEmployeeId,
        ResetEmployeePasswordRequestDto request,
        CancellationToken cancellationToken);
}
