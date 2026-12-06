using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Reports;

namespace MasnadFood.Api.Features.Reports;

public interface IReportsService
{
    Task<DailyFinancialReportDto> GetDailyFinancialReportAsync(
        DateOnly businessDate,
        CancellationToken cancellationToken);

    Task<PeriodFinancialReportDto> GetPeriodFinancialReportAsync(
        PeriodFinancialReportQueryDto query,
        CancellationToken cancellationToken);

    Task<PagedResponseDto<EmployeeParticipationReportItemDto>> GetEmployeeParticipationReportAsync(
        EmployeeParticipationQueryDto query,
        CancellationToken cancellationToken);
}
