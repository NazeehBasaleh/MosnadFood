using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.Reports;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Reports;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Provides read-only authoritative administrative financial and participation reports
/// computed from confirmed orders, immutable price/budget snapshots, excess collections,
/// reversals, and session delivery fees.
/// </summary>
[ApiController]
[Route("api/v1/reports")]
[Authorize(Policy = SecurityPolicies.AdminOnly)]
public sealed class ReportsController(IReportsService reportsService) : ControllerBase
{
    /// <summary>
    /// Returns the complete daily financial breakdown for a single company business date
    /// (including pending approval projections, self-approval counts, and financial completeness status).
    /// </summary>
    [HttpGet("daily-financial")]
    [ProducesResponseType(typeof(DailyFinancialReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DailyFinancialReportDto>> GetDailyFinancial(
        [FromQuery, Required] DateOnly? businessDate,
        CancellationToken cancellationToken)
    {
        var result = await reportsService.GetDailyFinancialReportAsync(businessDate!.Value, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Returns aggregated financial totals and per-day breakdown across a bounded date range
    /// supporting daily, weekly, monthly, and custom period analysis.
    /// </summary>
    [HttpGet("period-financial")]
    [ProducesResponseType(typeof(PeriodFinancialReportDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PeriodFinancialReportDto>> GetPeriodFinancial(
        [FromQuery] PeriodFinancialReportQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await reportsService.GetPeriodFinancialReportAsync(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Lists paginated employee participation, order outcome counts, and financial excess totals
    /// across a bounded date range using historical daily participant eligibility snapshots.
    /// </summary>
    [HttpGet("employee-participation")]
    [ProducesResponseType(typeof(PagedResponseDto<EmployeeParticipationReportItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<PagedResponseDto<EmployeeParticipationReportItemDto>>> GetEmployeeParticipation(
        [FromQuery] EmployeeParticipationQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await reportsService.GetEmployeeParticipationReportAsync(query, cancellationToken);
        return Ok(result);
    }
}
