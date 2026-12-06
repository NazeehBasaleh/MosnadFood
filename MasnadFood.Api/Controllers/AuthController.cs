using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using MasnadFood.Api.Features.Auth;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Provides JWT authentication, mandatory/voluntary password change, global logout, and caller profile retrieval.
/// </summary>
[ApiController]
[Route("api/v1/auth")]
public sealed class AuthController(
    IAuthService authService,
    ICurrentUserService currentUserService) : ControllerBase
{
    /// <summary>
    /// Authenticates an active user using Identity credentials and issues a short-lived JWT access token.
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimitPolicies.Login)]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status423Locked)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<LoginResponseDto>> Login(
        [FromBody] LoginRequestDto request,
        CancellationToken cancellationToken)
    {
        var response = await authService.LoginAsync(request, cancellationToken);
        return Ok(response);
    }

    /// <summary>
    /// Changes the authenticated user's password, clears MustChangePassword, rotates SecurityStamp,
    /// revokes all prior tokens, and issues a fresh access token after commit.
    /// </summary>
    [HttpPost("change-password")]
    [Authorize(Policy = SecurityPolicies.AllowPasswordChange)]
    [ProducesResponseType(typeof(LoginResponseDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<LoginResponseDto>> ChangePassword(
        [FromBody] ChangePasswordRequestDto request,
        CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var response = await authService.ChangePasswordAsync(userId, request, cancellationToken);
        return Ok(response);
    }

    /// <summary>
    /// Rotates the authenticated user's SecurityStamp (AD-08), revoking all active tokens across all devices.
    /// </summary>
    [HttpPost("logout")]
    [Authorize(Policy = SecurityPolicies.AllowPasswordChange)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        await authService.LogoutAsync(userId, cancellationToken);
        return NoContent();
    }

    /// <summary>
    /// Returns the authenticated caller's live server-verified profile, roles, active flag, and MustChangePassword status.
    /// </summary>
    [HttpGet("me")]
    [Authorize(Policy = SecurityPolicies.AllowPasswordChange)]
    [ProducesResponseType(typeof(CurrentUserDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status429TooManyRequests)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    public async Task<ActionResult<CurrentUserDto>> Me(CancellationToken cancellationToken)
    {
        var userId = currentUserService.GetRequiredUserId();
        var profile = await authService.GetMeAsync(userId, cancellationToken);
        return Ok(profile);
    }
}
