using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Features.Employees;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.Employees;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Manages employee and administrator accounts, soft deactivation, roles, and password resets.
/// </summary>
[ApiController]
[Route("api/v1/employees")]
[Authorize(Policy = SecurityPolicies.AdminOnly)]
public sealed class EmployeesController(
    IEmployeesService employeesService,
    ICurrentUserService currentUserService) : ControllerBase
{
    /// <summary>
    /// Returns a paginated, searchable, and filterable list of accounts.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(PagedResponseDto<EmployeeSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResponseDto<EmployeeSummaryDto>>> GetPaged(
        [FromQuery] EmployeesQueryDto query,
        CancellationToken cancellationToken)
    {
        var result = await employeesService.GetPagedAsync(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Returns profile details for a single account without exposing Identity security metadata.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(EmployeeDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<ActionResult<EmployeeDetailDto>> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await employeesService.GetByIdAsync(id, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Creates an active employee or administrator account with MustChangePassword = true
    /// and grants same-day eligibility when an open ordering window is active (AD-06).
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(EmployeeDetailDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EmployeeDetailDto>> Create(
        [FromBody] CreateEmployeeRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var created = await employeesService.CreateAsync(actorId, request, cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    /// <summary>
    /// Updates employee or administrator profile information and role membership while protecting the last active administrator.
    /// </summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(EmployeeDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EmployeeDetailDto>> Update(
        Guid id,
        [FromBody] UpdateEmployeeRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var updated = await employeesService.UpdateAsync(actorId, id, request, cancellationToken);
        return Ok(updated);
    }

    /// <summary>
    /// Softly activates or deactivates an account, revoking tokens on deactivation and granting same-day eligibility on reactivation.
    /// </summary>
    [HttpPatch("{id:guid}/status")]
    [ProducesResponseType(typeof(EmployeeDetailDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<ActionResult<EmployeeDetailDto>> SetStatus(
        Guid id,
        [FromBody] SetEmployeeStatusRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        var updated = await employeesService.SetStatusAsync(actorId, id, request, cancellationToken);
        return Ok(updated);
    }

    /// <summary>
    /// Resets another user's temporary password via ASP.NET Core Identity, enforces MustChangePassword = true,
    /// and revokes all prior tokens.
    /// </summary>
    [HttpPost("{id:guid}/reset-password")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ResetPassword(
        Guid id,
        [FromBody] ResetEmployeePasswordRequestDto request,
        CancellationToken cancellationToken)
    {
        var actorId = currentUserService.GetRequiredUserId();
        await employeesService.ResetPasswordAsync(actorId, id, request, cancellationToken);
        return NoContent();
    }
}
