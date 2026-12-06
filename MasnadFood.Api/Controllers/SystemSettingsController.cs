using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.SystemSettings;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.SystemSettings;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Reads and updates the singleton global system settings record (Id = 1).
/// </summary>
[ApiController]
[Route("api/v1/system-settings")]
[Authorize(Policy = SecurityPolicies.AdminOnly)]
public sealed class SystemSettingsController(
    ISystemSettingsService settingsService,
    ICurrentUserService currentUserService) : ControllerBase
{
    /// <summary>
    /// Returns the current global system settings including RowVersion and calculated IsConfigured state.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(SystemSettingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<SystemSettingDto>> Get(CancellationToken cancellationToken)
    {
        var setting = await settingsService.GetAsync(cancellationToken);
        return Ok(setting);
    }

    /// <summary>
    /// Updates configurable system settings for future sessions without modifying existing historical session snapshots.
    /// </summary>
    [HttpPut]
    [ProducesResponseType(typeof(SystemSettingDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<SystemSettingDto>> Update(
        [FromBody] UpdateSystemSettingRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var updated = await settingsService.UpdateAsync(actorId, request, cancellationToken);
        return Ok(updated);
    }
}
