using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace MasnadFood.Api.Infrastructure.BackgroundJobs;

/// <summary>
/// Internal ASP.NET Core health check reflecting <see cref="DailySessionScheduler"/> operational health.
/// Intentionally excluded from anonymous HTTP readiness/liveness failure loops during brief SQL outages
/// while surfacing transient degradation, persistent failures, and stale progress heartbeats
/// using safe non-confidential metadata.
/// </summary>
public sealed class DailySessionSchedulerHealthCheck(
    DailySessionSchedulerState state,
    IOptions<DailySessionSchedulerOptions>? optionsAccessor = null,
    TimeProvider? timeProvider = null) : IHealthCheck
{
    public const int PersistentFailureThreshold = 3;

    public Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var snapshot = state.GetSnapshot();
        var options = optionsAccessor?.Value ?? new DailySessionSchedulerOptions();
        var now = (timeProvider ?? TimeProvider.System).GetUtcNow();

        var data = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["enabled"] = snapshot.Enabled,
            ["consecutiveFailures"] = snapshot.ConsecutiveFailures,
            ["totalIterations"] = snapshot.TotalIterations,
            ["lastSafeOutcome"] = snapshot.LastSafeOutcome ?? "NotStarted"
        };

        if (!snapshot.Enabled)
        {
            return Task.FromResult(HealthCheckResult.Healthy(
                "Daily session scheduler is intentionally disabled by configuration.",
                data));
        }

        if (snapshot.ConsecutiveFailures >= PersistentFailureThreshold)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy(
                $"Daily session scheduler experienced {snapshot.ConsecutiveFailures} consecutive failures ({snapshot.LastFailureCategory ?? "Unknown"}).",
                data: data));
        }

        var lastProgress = snapshot.LastSuccessfulIterationAtUtc ?? snapshot.StartedAtUtc;
        var staleThreshold = TimeSpan.FromSeconds(Math.Max(120, options.PollingIntervalSeconds * 4));
        if (snapshot.StoppedAtUtc is null
            && lastProgress.HasValue
            && (now - lastProgress.Value) > staleThreshold)
        {
            return Task.FromResult(HealthCheckResult.Unhealthy(
                "Daily session scheduler heartbeat is stale (no completed progress within expected interval).",
                data: data));
        }

        if (snapshot.ConsecutiveFailures > 0)
        {
            return Task.FromResult(HealthCheckResult.Degraded(
                $"Daily session scheduler is recovering from transient failure ({snapshot.LastFailureCategory ?? "Unknown"}).",
                data: data));
        }

        return Task.FromResult(HealthCheckResult.Healthy(
            "Daily session scheduler is operating normally.",
            data));
    }
}
