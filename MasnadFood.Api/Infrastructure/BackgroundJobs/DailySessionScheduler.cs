using System.Data.Common;
using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Options;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Infrastructure.Security;

namespace MasnadFood.Api.Infrastructure.BackgroundJobs;

/// <summary>
/// Single-loop ASP.NET Core <see cref="BackgroundService"/> executing startup reconciliation
/// and non-overlapping periodic iterations via injected <see cref="TimeProvider"/>.
/// Coordinates safely across multiple API instances through existing SQL Server transaction
/// locks inside <see cref="IDailySessionLifecycleService"/> without duplicating business logic.
/// </summary>
public sealed class DailySessionScheduler(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    IOptions<DailySessionSchedulerOptions> optionsAccessor,
    DailySessionSchedulerState state,
    ILogger<DailySessionScheduler> logger) : BackgroundService
{
    private string? _lastLoggedSteadyKey;
    private DateOnly? _lastLoggedMissedDate;
    private bool _lastNotConfiguredLogged;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var opts = optionsAccessor.Value;
        var (_, _, _, startUtc) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        state.RecordStarted(opts.Enabled, new DateTimeOffset(startUtc, TimeSpan.Zero));

        if (!opts.Enabled)
        {
            logger.LogInformation("Daily session scheduler is disabled by configuration.");
            return;
        }

        logger.LogInformation(
            "Daily session scheduler started (PollingIntervalSeconds={PollingIntervalSeconds}, FailureRetryInitialSeconds={InitialRetrySeconds}, FailureRetryMaximumSeconds={MaxRetrySeconds}).",
            opts.PollingIntervalSeconds,
            opts.FailureRetryInitialSeconds,
            opts.FailureRetryMaximumSeconds);

        var startupPending = true;

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                var iterationStartUtc = timeProvider.GetUtcNow();
                var sw = Stopwatch.StartNew();
                state.RecordIterationStarted(iterationStartUtc);

                var succeeded = false;
                try
                {
                    await ExecuteSingleIterationAsync(startupPending, sw, stoppingToken);
                    startupPending = false;
                    succeeded = true;
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex) when (IsTransientInfrastructureFailure(ex, stoppingToken))
                {
                    sw.Stop();
                    var failureCategory = ex.GetType().Name;
                    state.RecordIterationFailed(timeProvider.GetUtcNow(), "TransientFailure", failureCategory);

                    var snapshot = state.GetSnapshot();
                    var retryDelay = ComputeBoundedBackoff(snapshot.ConsecutiveFailures, opts);
                    var (businessDate, localTime, _, utcNow) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);

                    logger.LogWarning(
                        "Daily session scheduler temporary failure on {ExceptionCategory} (Attempt={RetryAttempt}, RetryInSeconds={RetrySeconds:F1}, DurationMs={DurationMs}, BusinessDate={BusinessDate}, CompanyLocalTime={CompanyLocalTime}, UtcNow={UtcNow:O}).",
                        failureCategory,
                        snapshot.ConsecutiveFailures,
                        retryDelay.TotalSeconds,
                        sw.ElapsedMilliseconds,
                        businessDate,
                        localTime.ToString("HH:mm:ss"),
                        utcNow);

                    await WaitAsync(retryDelay, stoppingToken);
                    continue;
                }
                catch (Exception ex)
                {
                    sw.Stop();
                    var failureCategory = ex.GetType().Name;
                    state.RecordIterationFailed(timeProvider.GetUtcNow(), "UnexpectedError", failureCategory);

                    var snapshot = state.GetSnapshot();
                    var retryDelay = ComputeBoundedBackoff(snapshot.ConsecutiveFailures, opts);
                    var (businessDate, localTime, _, utcNow) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);

                    logger.LogError(
                        ex,
                        "Daily session scheduler unexpected failure ({ExceptionCategory}, ConsecutiveFailures={ConsecutiveFailures}, RetryInSeconds={RetrySeconds:F1}, DurationMs={DurationMs}, BusinessDate={BusinessDate}, CompanyLocalTime={CompanyLocalTime}, UtcNow={UtcNow:O}).",
                        failureCategory,
                        snapshot.ConsecutiveFailures,
                        retryDelay.TotalSeconds,
                        sw.ElapsedMilliseconds,
                        businessDate,
                        localTime.ToString("HH:mm:ss"),
                        utcNow);

                    await WaitAsync(retryDelay, stoppingToken);
                    continue;
                }

                if (succeeded)
                {
                    await WaitAsync(TimeSpan.FromSeconds(opts.PollingIntervalSeconds), stoppingToken);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal graceful shutdown cancellation.
        }
        finally
        {
            var shutdownUtc = timeProvider.GetUtcNow();
            state.RecordStopped(shutdownUtc);
            logger.LogInformation("Daily session scheduler stopped at {UtcNow:O}.", shutdownUtc);
        }
    }

    private async Task ExecuteSingleIterationAsync(
        bool isStartup,
        Stopwatch sw,
        CancellationToken stoppingToken)
    {
        var priorFailures = state.GetSnapshot().ConsecutiveFailures;

        await using var scope = scopeFactory.CreateAsyncScope();
        var lifecycle = scope.ServiceProvider.GetRequiredService<IDailySessionLifecycleService>();

        var recovery = await lifecycle.ReconcileStartupAsync(stoppingToken);
        sw.Stop();

        var (businessDate, localTime, _, utcNow) = CompanyTimeZoneHelper.GetAuthoritativeCompanyNow(timeProvider);
        var closedResults = recovery.OverdueClosings
            .Where(c => c.Outcome == SessionClosingOutcome.Closed)
            .ToList();

        var outcomeLabel = BuildSafeOutcomeLabel(isStartup, closedResults.Count, recovery.TodayOpening.Outcome);
        state.RecordIterationSucceeded(timeProvider.GetUtcNow(), outcomeLabel);

        if (priorFailures > 0)
        {
            logger.LogInformation(
                "Daily session scheduler recovered after {PriorFailures} failure(s) (BusinessDate={BusinessDate}, Outcome={Outcome}, DurationMs={DurationMs}, UtcNow={UtcNow:O}).",
                priorFailures,
                businessDate,
                outcomeLabel,
                sw.ElapsedMilliseconds,
                utcNow);
        }

        if (isStartup)
        {
            logger.LogInformation(
                "Daily session scheduler startup reconciliation finished (BusinessDate={BusinessDate}, ClosedCount={ClosedCount}, TodayOutcome={TodayOutcome}, MissedToday={MissedToday}, DurationMs={DurationMs}, CompanyLocalTime={CompanyLocalTime}, UtcNow={UtcNow:O}).",
                recovery.TodayOpening.BusinessDate,
                closedResults.Count,
                recovery.TodayOpening.Outcome,
                recovery.TodayIsMissedSession,
                sw.ElapsedMilliseconds,
                localTime.ToString("HH:mm:ss"),
                utcNow);
        }

        foreach (var closed in closedResults)
        {
            logger.LogInformation(
                "Daily session automatically closed (BusinessDate={BusinessDate}, SessionId={SessionId}, DurationMs={DurationMs}, CompanyLocalTime={CompanyLocalTime}, UtcNow={UtcNow:O}).",
                closed.BusinessDate,
                closed.DailySessionId,
                sw.ElapsedMilliseconds,
                localTime.ToString("HH:mm:ss"),
                utcNow);
        }

        if (recovery.TodayOpening.Outcome == SessionOpeningOutcome.Opened)
        {
            _lastNotConfiguredLogged = false;
            _lastLoggedMissedDate = null;
            _lastLoggedSteadyKey = null;

            logger.LogInformation(
                "Daily session automatically opened (BusinessDate={BusinessDate}, SessionId={SessionId}, ParticipantsCreated={ParticipantsCreated}, DurationMs={DurationMs}, CompanyLocalTime={CompanyLocalTime}, UtcNow={UtcNow:O}).",
                recovery.TodayOpening.BusinessDate,
                recovery.TodayOpening.DailySessionId,
                recovery.TodayOpening.ParticipantsCreated,
                sw.ElapsedMilliseconds,
                localTime.ToString("HH:mm:ss"),
                utcNow);
            return;
        }

        if (recovery.TodayOpening.Outcome == SessionOpeningOutcome.SystemNotConfigured)
        {
            if (!_lastNotConfiguredLogged)
            {
                _lastNotConfiguredLogged = true;
                logger.LogWarning(
                    "Daily session opening skipped because SystemSettings configuration is incomplete (BusinessDate={BusinessDate}, DurationMs={DurationMs}, CompanyLocalTime={CompanyLocalTime}, UtcNow={UtcNow:O}).",
                    recovery.TodayOpening.BusinessDate,
                    sw.ElapsedMilliseconds,
                    localTime.ToString("HH:mm:ss"),
                    utcNow);
            }

            return;
        }

        _lastNotConfiguredLogged = false;

        if (recovery.TodayIsMissedSession)
        {
            if (_lastLoggedMissedDate != recovery.TodayOpening.BusinessDate)
            {
                _lastLoggedMissedDate = recovery.TodayOpening.BusinessDate;
                logger.LogWarning(
                    "Missed daily session detected after ordering cutoff with no session opened (BusinessDate={BusinessDate}, DurationMs={DurationMs}, CompanyLocalTime={CompanyLocalTime}, UtcNow={UtcNow:O}).",
                    recovery.TodayOpening.BusinessDate,
                    sw.ElapsedMilliseconds,
                    localTime.ToString("HH:mm:ss"),
                    utcNow);
            }

            return;
        }

        // Throttle steady-state no-op iterations (BeforeOpeningWindow, AlreadyOpen, SessionNotOpenableState) to state changes only.
        var steadyKey = $"{recovery.TodayOpening.BusinessDate:yyyy-MM-dd}:{recovery.TodayOpening.Outcome}";
        if (!string.Equals(_lastLoggedSteadyKey, steadyKey, StringComparison.Ordinal))
        {
            _lastLoggedSteadyKey = steadyKey;
            logger.LogDebug(
                "Daily session scheduler iteration steady state (BusinessDate={BusinessDate}, SessionId={SessionId}, Outcome={Outcome}, DurationMs={DurationMs}, CompanyLocalTime={CompanyLocalTime}).",
                recovery.TodayOpening.BusinessDate,
                recovery.TodayOpening.DailySessionId,
                recovery.TodayOpening.Outcome,
                sw.ElapsedMilliseconds,
                localTime.ToString("HH:mm:ss"));
        }
    }

    private async Task WaitAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        await Task.Delay(delay, timeProvider, stoppingToken);
    }

    public static TimeSpan ComputeBoundedBackoff(int consecutiveFailures, DailySessionSchedulerOptions options)
    {
        var initial = Math.Max(1, options.FailureRetryInitialSeconds);
        var maximum = Math.Max(initial, options.FailureRetryMaximumSeconds);
        var exponent = Math.Clamp(consecutiveFailures - 1, 0, 10);
        var baseSeconds = Math.Min(maximum, initial * Math.Pow(2d, exponent));

        // Apply small deterministic/bounded jitter (0..+10%) when cap > baseSeconds to avoid thundering herds.
        if (baseSeconds < maximum)
        {
            var maxJitterSeconds = Math.Min(maximum - baseSeconds, baseSeconds * 0.10d);
            baseSeconds += Random.Shared.NextDouble() * maxJitterSeconds;
        }

        return TimeSpan.FromSeconds(Math.Min(maximum, baseSeconds));
    }

    public static bool IsTransientInfrastructureFailure(Exception ex, CancellationToken shutdownToken)
    {
        if (ex is OperationCanceledException)
        {
            return !shutdownToken.IsCancellationRequested;
        }

        for (var cur = ex; cur is not null; cur = cur.InnerException!)
        {
            if (cur is SqlException or TimeoutException or DbException)
            {
                return true;
            }

            if (cur is InvalidOperationException inv
                && inv.Message.Contains("SQL Server transaction lock", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string BuildSafeOutcomeLabel(bool isStartup, int closedCount, SessionOpeningOutcome openingOutcome)
    {
        var prefix = isStartup ? "Reconcile:" : "Tick:";
        if (closedCount > 0 && openingOutcome == SessionOpeningOutcome.Opened)
        {
            return $"{prefix}Closed({closedCount})+Opened";
        }

        if (closedCount > 0)
        {
            return $"{prefix}Closed({closedCount})+{openingOutcome}";
        }

        return openingOutcome == SessionOpeningOutcome.AfterClosingWindow
            ? $"{prefix}MissedSession"
            : $"{prefix}{openingOutcome}";
    }
}
