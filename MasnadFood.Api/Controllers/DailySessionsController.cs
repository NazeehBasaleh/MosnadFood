using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Features.Payments;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Payments;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Provides read-only daily lunch session status, participant eligibility, and administrative session summaries.
/// Automatic opening and closing lifecycle operations are executed internally without public manual open/close endpoints.
/// </summary>
[ApiController]
[Route("api/v1/daily-sessions")]
public sealed class DailySessionsController(
    IDailySessionsService dailySessionsService,
    IPaymentQueryService paymentQueryService,
    IDailySessionExportService exportService,
    IDailySessionCompletionService completionService,
    ICurrentUserService currentUserService) : ControllerBase
{
    /// <summary>
    /// Evaluates today's authoritative ordering window, immutable session snapshots,
    /// caller eligibility, and the caller's own order status without performing writes.
    /// </summary>
    [HttpGet("current")]
    [Authorize(Policy = SecurityPolicies.AuthenticatedActiveUser)]
    [ProducesResponseType(typeof(CurrentDailySessionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<CurrentDailySessionDto>> GetCurrent(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var current = await dailySessionsService.GetCurrentAsync(userId, cancellationToken);
        return Ok(current);
    }

    /// <summary>
    /// Lists persisted daily lunch sessions with date-range, status filtering, and financial summaries.
    /// Does not fabricate virtual rows for missing dates.
    /// </summary>
    [HttpGet]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(PagedResponseDto<DailySessionSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResponseDto<DailySessionSummaryDto>>> GetPaged(
        [FromQuery] DailySessionsQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await dailySessionsService.GetPagedAsync(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Returns full financial breakdown, order status counts, snapshots, and advisory workflow availability
    /// for a single persisted daily session.
    /// </summary>
    [HttpGet("{id:int}")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(DailySessionDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<DailySessionDetailDto>> GetById(
        int id,
        CancellationToken cancellationToken)
    {
        var detail = await dailySessionsService.GetByIdAsync(id, cancellationToken);
        return Ok(detail);
    }

    /// <summary>
    /// Lists collectible and settled employee excess obligations for a daily lunch session.
    /// </summary>
    [HttpGet("{id:int}/collections")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(DailySessionCollectionsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DailySessionCollectionsDto>> GetCollections(
        int id,
        [FromQuery] DailySessionCollectionsQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await paymentQueryService.GetDailySessionCollectionsAsync(id, query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Previews confirmed aggregated restaurant order items and export eligibility without mutating session state.
    /// </summary>
    [HttpGet("{id:int}/export/preview")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(DailySessionExportPreviewDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DailySessionExportPreviewDto>> GetExportPreview(
        int id,
        CancellationToken cancellationToken)
    {
        var preview = await exportService.GetExportPreviewAsync(id, cancellationToken);
        return Ok(preview);
    }

    /// <summary>
    /// Exports a closed session to the restaurant by generating the aggregated Arabic RTL PDF order
    /// outside SQL locks and transitioning Closed -> Exported only after snapshot consistency verification.
    /// </summary>
    [HttpPost("{id:int}/export")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [Produces("application/pdf", "application/problem+json")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK, "application/pdf")]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> Export(
        int id,
        [FromBody] ConcurrencyCommandDto request,
        CancellationToken cancellationToken)
    {
        var adminUserId = currentUserService.GetRequiredUserId();
        var pdf = await exportService.ExportSessionAsync(adminUserId, id, request, cancellationToken);
        return PdfFileResult(pdf);
    }

    /// <summary>
    /// Reproducibly renders and downloads the historical restaurant PDF for an Exported or normal Completed session.
    /// </summary>
    [HttpGet("{id:int}/export/pdf")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [Produces("application/pdf", "application/problem+json")]
    [ProducesResponseType(typeof(FileContentResult), StatusCodes.Status200OK, "application/pdf")]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status500InternalServerError)]
    public async Task<IActionResult> DownloadExportPdf(
        int id,
        CancellationToken cancellationToken)
    {
        var pdf = await exportService.DownloadExportedPdfAsync(id, cancellationToken);
        return PdfFileResult(pdf);
    }

    /// <summary>
    /// Completes a daily lunch session atomically using Normal meal settlement (AD-10, FIN-11)
    /// or ZeroOrder completion (AD-07).
    /// </summary>
    [HttpPost("{id:int}/complete")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    [ProducesResponseType(typeof(DailySessionDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<DailySessionDetailDto>> Complete(
        int id,
        [FromBody] CompleteDailySessionRequestDto request,
        CancellationToken cancellationToken)
    {
        var adminUserId = currentUserService.GetRequiredUserId();
        var detail = await completionService.CompleteSessionAsync(adminUserId, id, request, cancellationToken);
        return Ok(detail);
    }

    private FileContentResult PdfFileResult(RestaurantPdfDownloadResult pdf)
    {
        Response.Headers.CacheControl = "no-store, no-cache, must-revalidate";
        Response.Headers.Pragma = "no-cache";
        return File(pdf.Content, "application/pdf", pdf.FileName);
    }
}
