using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Employees;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class EmployeesApiClient(IApiClient apiClient) : IEmployeesApiClient
{
    public Task<ApiResult<PagedResponseDto<EmployeeSummaryDto>>> GetPagedAsync(
        EmployeesQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("search", query.Search)
            .Add("isActive", query.IsActive)
            .Add("role", query.Role)
            .Add("mustChangePassword", query.MustChangePassword)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .Add("sortBy", query.SortBy)
            .AddEnum("sortDirection", (MasnadFood.Core.Contracts.Common.SortDirection?)query.SortDirection)
            .BuildUrl("employees");

        return apiClient.GetAsync<PagedResponseDto<EmployeeSummaryDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<EmployeeDetailDto>> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default) =>
        apiClient.GetAsync<EmployeeDetailDto>(
            $"employees/{id:D}",
            requiresAuthentication: true,
            cancellationToken);

    public Task<ApiResult<EmployeeDetailDto>> CreateAsync(
        CreateEmployeeRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostAsync<CreateEmployeeRequestDto, EmployeeDetailDto>(
            "employees",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<EmployeeDetailDto>> UpdateAsync(
        Guid id,
        UpdateEmployeeRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PutAsync<UpdateEmployeeRequestDto, EmployeeDetailDto>(
            $"employees/{id:D}",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<EmployeeDetailDto>> SetStatusAsync(
        Guid id,
        SetEmployeeStatusRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PatchAsync<SetEmployeeStatusRequestDto, EmployeeDetailDto>(
            $"employees/{id:D}/status",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult> ResetPasswordAsync(
        Guid id,
        ResetEmployeePasswordRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return apiClient.PostNoContentAsync(
            $"employees/{id:D}/reset-password",
            request,
            requiresAuthentication: true,
            cancellationToken);
    }
}
