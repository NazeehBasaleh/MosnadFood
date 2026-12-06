using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MasnadFood.Api.Infrastructure.Configuration;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.ExceptionHandling;
using MasnadFood.Api.Infrastructure.Health;
using MasnadFood.Core.Contracts.Common;

namespace MasnadFood.Api.Controllers;

/// <summary>
/// Provides lightweight anonymous liveness and SQL Server readiness probes.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route("api/v1/health")]
public sealed class HealthController(
    IDatabaseReadinessChecker readinessChecker,
    TimeProvider timeProvider) : ControllerBase
{
    /// <summary>
    /// Verifies that the API process is responding without requiring database connectivity.
    /// </summary>
    [HttpGet("live")]
    [ProducesResponseType(typeof(HealthStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status429TooManyRequests)]
    public ActionResult<HealthStatusDto> GetLiveness() =>
        Ok(new HealthStatusDto("Healthy", timeProvider.GetUtcNow()));

    /// <summary>
    /// Verifies essential API readiness including read-only SQL Server connectivity.
    /// </summary>
    [HttpGet("ready")]
    [ProducesResponseType(typeof(HealthStatusDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    [ProducesResponseType(typeof(ApiProblemDetails), StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> GetReadiness(CancellationToken cancellationToken)
    {
        var isReady = await readinessChecker.IsReadyAsync(cancellationToken);
        if (!isReady)
        {
            var problem = ApiProblemDetailsFactory.Create(
                HttpContext,
                StatusCodes.Status503ServiceUnavailable,
                ApiErrorCodes.ServiceUnavailable,
                "Service unavailable",
                "Essential database dependency is currently unavailable.");

            return StatusCode(StatusCodes.Status503ServiceUnavailable, problem);
        }

        return Ok(new HealthStatusDto("Healthy", timeProvider.GetUtcNow()));
    }
}
