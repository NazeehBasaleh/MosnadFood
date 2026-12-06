using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Reports;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

/// <summary>
/// Typed API client for authoritative financial and employee participation reports.
/// </summary>
public interface IReportsApiClient
{
    Task<ApiResult<DailyFinancialReportDto>> GetDailyFinancialAsync(
        DateOnly businessDate,
        CancellationToken cancellationToken = default);

    Task<ApiResult<PeriodFinancialReportDto>> GetPeriodFinancialAsync(
        PeriodFinancialReportQueryDto query,
        CancellationToken cancellationToken = default);

    Task<ApiResult<PagedResponseDto<EmployeeParticipationReportItemDto>>> GetEmployeeParticipationAsync(
        EmployeeParticipationQueryDto query,
        CancellationToken cancellationToken = default);
}
