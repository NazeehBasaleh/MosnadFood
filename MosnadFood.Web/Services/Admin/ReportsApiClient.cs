using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Reports;
using MosnadFood.Web.Services.Api;

namespace MosnadFood.Web.Services.Admin;

public sealed class ReportsApiClient(IApiClient apiClient) : IReportsApiClient
{
    public Task<ApiResult<DailyFinancialReportDto>> GetDailyFinancialAsync(
        DateOnly businessDate,
        CancellationToken cancellationToken = default)
    {
        var url = new QueryStringBuilder()
            .Add("businessDate", businessDate)
            .BuildUrl("reports/daily-financial");

        return apiClient.GetAsync<DailyFinancialReportDto>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<PeriodFinancialReportDto>> GetPeriodFinancialAsync(
        PeriodFinancialReportQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("fromDate", query.FromDate)
            .Add("toDate", query.ToDate)
            .BuildUrl("reports/period-financial");

        return apiClient.GetAsync<PeriodFinancialReportDto>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }

    public Task<ApiResult<PagedResponseDto<EmployeeParticipationReportItemDto>>> GetEmployeeParticipationAsync(
        EmployeeParticipationQueryDto query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        var url = new QueryStringBuilder()
            .Add("fromDate", query.FromDate)
            .Add("toDate", query.ToDate)
            .Add("userId", query.UserId)
            .Add("hasOutstandingExcessOnly", query.HasOutstandingExcessOnly)
            .Add("page", query.Page)
            .Add("pageSize", query.PageSize)
            .BuildUrl("reports/employee-participation");

        return apiClient.GetAsync<PagedResponseDto<EmployeeParticipationReportItemDto>>(
            url,
            requiresAuthentication: true,
            cancellationToken);
    }
}
