using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using MasnadFood.Api.Infrastructure.Errors;
using MasnadFood.Api.Infrastructure.Security;
using MasnadFood.Core.Constants;
using MasnadFood.Core.Contracts.Auth;
using MasnadFood.Core.Contracts.Common;
using MasnadFood.Core.Contracts.DailySessions;
using MasnadFood.Core.Contracts.Orders;
using MasnadFood.Core.Contracts.Reports;
using MasnadFood.Core.Enums;

namespace MasnadFood.ApiTests.TestHost;

/// <summary>
/// Test-only controller registered exclusively inside <see cref="MasnadFoodApiFactory"/>
/// to verify real ASP.NET Core MVC model binding, validation sanitization, JSON serialization,
/// centralized exception handling, and authorization policies without exposing diagnostic endpoints in production code.
/// </summary>
[ApiController]
[Route("_test")]
public sealed class DiagnosticTestController(ICurrentUserService currentUser) : ControllerBase
{
    [HttpPost("echo-order")]
    [AllowAnonymous]
    public IActionResult EchoOrder([FromBody] ReviseAndSubmitMyOrderRequestDto request) => Ok(request);

    [HttpPost("concurrency")]
    [AllowAnonymous]
    public IActionResult CheckConcurrency([FromBody] ConcurrencyCommandDto request) => Ok(request);

    [HttpPost("login-shape")]
    [AllowAnonymous]
    public IActionResult CheckLoginShape([FromBody] LoginRequestDto request) => Ok(new { accepted = true });

    public sealed record EnumProbeDto(DailySessionCompletionMode Mode);

    [HttpPost("enum-check")]
    [AllowAnonymous]
    public IActionResult CheckEnum([FromBody] EnumProbeDto request) => Ok(request);

    [HttpGet("period-query")]
    [AllowAnonymous]
    public IActionResult CheckPeriodQuery([FromQuery] PeriodFinancialReportQueryDto query) => Ok(query);

    [HttpGet("roundtrip-session")]
    [AllowAnonymous]
    public ActionResult<CurrentDailySessionDto> RoundTripSession() =>
        Ok(new CurrentDailySessionDto(
            SessionOperationalStatus.Open,
            true,
            10,
            new DateOnly(2026, 12, 6),
            new DateTimeOffset(2026, 12, 6, 7, 15, 0, TimeSpan.Zero),
            DailySessionStatus.Open,
            true,
            true,
            true,
            2100,
            true,
            "Mosnad Kitchen",
            5000m,
            500m,
            new TimeOnly(8, 0, 0),
            new TimeOnly(10, 50, 0),
            SystemDefaults.TimeZoneId,
            SystemDefaults.CurrencyCode,
            OrderStatus.Confirmed,
            50));

    [HttpGet("throw/app-conflict")]
    [AllowAnonymous]
    public IActionResult ThrowConflict() =>
        throw new ConflictException(
            ApiErrorCodes.OrderRevisionConflict,
            "Order revision mismatch.",
            details: new OrderRevisionConflictErrorDetailDto(1, 2));

    [HttpGet("throw/app-rule")]
    [AllowAnonymous]
    public IActionResult ThrowBusinessRule() =>
        throw new BusinessRuleException(
            ApiErrorCodes.SessionCompletionBlockedUnpaidExcess,
            "Unpaid employee excess blocks completion.",
            StatusCodes.Status409Conflict);

    [HttpGet("throw/concurrency")]
    [AllowAnonymous]
    public IActionResult ThrowConcurrency() =>
        throw new DbUpdateConcurrencyException("Simulated EF concurrency conflict");

    [HttpGet("throw/unknown")]
    [AllowAnonymous]
    public IActionResult ThrowUnknown() =>
        throw new InvalidOperationException("Simulated failure containing sensitive SQL Server=10.0.0.5;Password=Secret!");

    [HttpGet("auth/allow-password-change")]
    [Authorize(Policy = SecurityPolicies.AllowPasswordChange)]
    public IActionResult ProbeAllowPasswordChange() =>
        Ok(new { userId = currentUser.GetRequiredUserId(), policy = SecurityPolicies.AllowPasswordChange });

    [HttpGet("auth/active-user")]
    [Authorize(Policy = SecurityPolicies.AuthenticatedActiveUser)]
    public IActionResult ProbeActiveUser() =>
        Ok(new { userId = currentUser.GetRequiredUserId(), policy = SecurityPolicies.AuthenticatedActiveUser });

    [HttpGet("auth/employee")]
    [Authorize(Policy = SecurityPolicies.ActiveEmployee)]
    public IActionResult ProbeEmployee() =>
        Ok(new { userId = currentUser.GetRequiredUserId(), roles = currentUser.Roles, policy = SecurityPolicies.ActiveEmployee });

    [HttpGet("auth/admin")]
    [Authorize(Policy = SecurityPolicies.AdminOnly)]
    public IActionResult ProbeAdmin() =>
        Ok(new { userId = currentUser.GetRequiredUserId(), roles = currentUser.Roles, policy = SecurityPolicies.AdminOnly });

    [HttpGet("auth/fallback")]
    public IActionResult ProbeFallbackPolicy() =>
        Ok(new { userId = currentUser.GetRequiredUserId(), policy = "FallbackPolicy" });
}
