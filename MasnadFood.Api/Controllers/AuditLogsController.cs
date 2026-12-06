using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.AuditLogs;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.AuditLogs;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Provides read-only paginated querying over immutable <c>AuditLogs</c>
/// for administrative compliance, financial traceability, and incident investigation.
/// </summary>
[ApiController]
[Route("api/v1/audit-logs")]
[Authorize(Policy = SecurityPolicies.AdminOnly)]
public sealed class AuditLogsController(IAuditLogQueryService auditLogQueryService) : ControllerBase
{
    /// <summary>
    /// Queries paginated immutable audit log entries filtered by UTC timestamp window,
    /// actor, action, and target entity without exposing security secrets.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResponseDto<AuditLogDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResponseDto<AuditLogDto>>> GetPaged(
        [FromQuery] AuditLogsQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await auditLogQueryService.GetPagedAsync(query, cancellationToken);
        return Ok(result);
    }
}
