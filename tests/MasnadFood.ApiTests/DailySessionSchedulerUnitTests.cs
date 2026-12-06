using System.ComponentModel.DataAnnotations;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MasnadFood.Api.Features.AuditLogs;
using MasnadFood.Api.Features.DailySessions;
using MasnadFood.Api.Features.Orders;
using MasnadFood.Api.Features.Reports;
using MasnadFood.Api.Infrastructure.BackgroundJobs;
using MasnadFood.ApiTests.TestHost;
using MasnadFood.Core.Contracts.Validation;
using MasnadFood.Core.Enums;

namespace MasnadFood.ApiTests;

public sealed class DailySessionSchedulerUnitTests
{
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];
        private readonly Lock _gate = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_gate)
            {
                Entries.Add((logLevel, formatter(state, exception)));
            }
        }
    }

    private sealed class DelegateLifecycleService(
        Func<CancellationToken, Task<SessionRecoveryResult>> onReconcile) : IDailySessionLifecycleService
    {
        public int ActiveCalls;
        public int MaxObservedConcurrency;
        public int TotalCalls;

        public Task<SessionOpeningResult> OpenTodaySessionAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SessionClosingResult> CloseTodaySessionAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SessionClosingResult> CloseSessionForDateAsync(DateOnly businessDate, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<SessionClosingResult>> CloseOverdueOpenSessionsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async Task<SessionRecoveryResult> ReconcileStartupAsync(CancellationToken cancellationToken = default)
        {
            var current = Interlocked.Increment(ref ActiveCalls);
            Interlocked.Increment(ref TotalCalls);

            int max;
            do
            {
                max = Volatile.Read(ref MaxObservedConcurrency);
                if (current <= max) break;
            } while (Interlocked.CompareExchange(ref MaxObservedConcurrency, current, max) != max);

            try
            {
                return await onReconcile(cancellationToken);
            }
            finally
            {
                Interlocked.Decrement(ref ActiveCalls);
            }
        }
    }

    private sealed class CountingScopeFactory(
        Func<IDailySessionLifecycleService> serviceFactory) : IServiceScopeFactory
    {
        public int CreatedScopes;
        public int DisposedScopes;

        public IServiceScope CreateScope()
        {
            Interlocked.Increment(ref CreatedScopes);
            return new FakeScope(serviceFactory(), () => Interlocked.Increment(ref DisposedScopes));
        }

        private sealed class FakeScope(
            IDailySessionLifecycleService lifecycle,
            Action onDispose) : IServiceScope, IServiceProvider
        {
            public IServiceProvider ServiceProvider => this;

            public object? GetService(Type serviceType) =>
                serviceType == typeof(IDailySessionLifecycleService) ? lifecycle : null;

            public void Dispose() => onDispose();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 4000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 > deadline)
            {
                throw new TimeoutException("Timed out waiting for scheduler state condition.");
            }

            await Task.Delay(10);
        }
    }

    [Fact]
    public void SchedulerOptions_ValidatesBoundsAndRetryRelationship()
    {
        var valid = new DailySessionSchedulerOptions
        {
            Enabled = true,
            PollingIntervalSeconds = 15,
            FailureRetryInitialSeconds = 5,
            FailureRetryMaximumSeconds = 60
        };
        Assert.Empty(ContractValidationHelper.ValidateObjectGraph(valid));

        var invertedRetry = new DailySessionSchedulerOptions
        {
            FailureRetryInitialSeconds = 30,
            FailureRetryMaximumSeconds = 10
        };
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(invertedRetry));

        var zeroPoll = new DailySessionSchedulerOptions { PollingIntervalSeconds = 0 };
        Assert.NotEmpty(ContractValidationHelper.ValidateObjectGraph(zeroPoll));
    }

    [Fact]
    public async Task Scheduler_WhenDisabled_RecordsDisabledStateWithoutRunningIterations_AndHealthCheckIsHealthy()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 10, 5, 0, 0, TimeSpan.Zero));
        var state = new DailySessionSchedulerState();
        var logger = new CapturingLogger<DailySessionScheduler>();
        var lifecycle = new DelegateLifecycleService(_ => throw new InvalidOperationException("Should not run."));
        var scopeFactory = new CountingScopeFactory(() => lifecycle);

        using var scheduler = new DailySessionScheduler(
            scopeFactory,
            time,
            Options.Create(new DailySessionSchedulerOptions { Enabled = false }),
            state,
            logger);

        await scheduler.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => state.GetSnapshot().StartedAtUtc.HasValue);
        await scheduler.StopAsync(CancellationToken.None);

        var snap = state.GetSnapshot();
        Assert.False(snap.Enabled);
        Assert.Equal("Disabled", snap.LastSafeOutcome);
        Assert.Equal(0, snap.TotalIterations);
        Assert.Equal(0, scopeFactory.CreatedScopes);
        Assert.False(snap.IsDegraded);

        var hc = new DailySessionSchedulerHealthCheck(state);
        var hcResult = await hc.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Healthy, hcResult.Status);
    }

    [Fact]
    public async Task Scheduler_StartupAndPeriodicTicks_UseFreshScopesNonOverlapping_AndTimeProviderAdvancement()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 10, 4, 59, 0, TimeSpan.Zero)); // 07:59 Aden
        var state = new DailySessionSchedulerState();
        var logger = new CapturingLogger<DailySessionScheduler>();
        var lifecycle = new DelegateLifecycleService(_ =>
        {
            var date = new DateOnly(2026, 12, 10);
            var local = time.GetUtcNow().AddHours(3).TimeOfDay;
            var outcome = local < new TimeSpan(8, 0, 0)
                ? SessionOpeningOutcome.BeforeOpeningWindow
                : SessionOpeningOutcome.Opened;
            return Task.FromResult(new SessionRecoveryResult(
                [],
                new SessionOpeningResult(outcome, date, outcome == SessionOpeningOutcome.Opened ? 10 : null, outcome == SessionOpeningOutcome.Opened ? 4 : 0),
                false));
        });
        var scopeFactory = new CountingScopeFactory(() => lifecycle);

        using var scheduler = new DailySessionScheduler(
            scopeFactory,
            time,
            Options.Create(new DailySessionSchedulerOptions
            {
                Enabled = true,
                PollingIntervalSeconds = 15,
                FailureRetryInitialSeconds = 5,
                FailureRetryMaximumSeconds = 60
            }),
            state,
            logger);

        await scheduler.StartAsync(CancellationToken.None);
        await WaitUntilAsync(() => state.GetSnapshot().TotalIterations >= 1 && time.PendingTimerCount == 1);

        Assert.Equal("Reconcile:BeforeOpeningWindow", state.GetSnapshot().LastSafeOutcome);
        Assert.Equal(1, scopeFactory.CreatedScopes);
        Assert.Equal(1, scopeFactory.DisposedScopes);

        // Advance deterministically by 15s (now 07:59:15) -> 2nd steady BeforeOpeningWindow tick
        time.Advance(TimeSpan.FromSeconds(15));
        await WaitUntilAsync(() => state.GetSnapshot().TotalIterations >= 2 && time.PendingTimerCount == 1);

        // Advance to 08:00:00 -> Opened tick
        time.SetUtcNow(new DateTimeOffset(2026, 12, 10, 5, 0, 0, TimeSpan.Zero));
        await WaitUntilAsync(() => state.GetSnapshot().TotalIterations >= 3 && time.PendingTimerCount == 1);
        Assert.Equal("Tick:Opened", state.GetSnapshot().LastSafeOutcome);

        // Graceful shutdown while waiting on timer
        await scheduler.StopAsync(CancellationToken.None);
        var finalSnap = state.GetSnapshot();
        Assert.NotNull(finalSnap.StoppedAtUtc);
        Assert.Equal(0, finalSnap.ConsecutiveFailures);
        Assert.Equal(1, lifecycle.MaxObservedConcurrency);
        Assert.Equal(scopeFactory.CreatedScopes, scopeFactory.DisposedScopes);
    }

    [Fact]
    public async Task Scheduler_FailuresApplyBoundedBackoff_TransitionHealthStates_ThrottleLogs_AndRecoverCleanly()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 10, 4, 30, 0, TimeSpan.Zero));
        var state = new DailySessionSchedulerState();
        var logger = new CapturingLogger<DailySessionScheduler>();
        var callNumber = 0;

        var lifecycle = new DelegateLifecycleService(_ =>
        {
            var n = Interlocked.Increment(ref callNumber);
            if (n <= 3)
            {
                throw new TimeoutException($"Transient SQL outage #{n}");
            }

            if (n == 4)
            {
                return Task.FromResult(new SessionRecoveryResult(
                    [],
                    new SessionOpeningResult(SessionOpeningOutcome.SystemNotConfigured, new DateOnly(2026, 12, 10), null, 0),
                    false));
            }

            return Task.FromResult(new SessionRecoveryResult(
                [],
                new SessionOpeningResult(SessionOpeningOutcome.SystemNotConfigured, new DateOnly(2026, 12, 10), null, 0),
                false));
        });

        var scopeFactory = new CountingScopeFactory(() => lifecycle);
        var opts = new DailySessionSchedulerOptions
        {
            Enabled = true,
            PollingIntervalSeconds = 15,
            FailureRetryInitialSeconds = 5,
            FailureRetryMaximumSeconds = 60
        };

        using var scheduler = new DailySessionScheduler(scopeFactory, time, Options.Create(opts), state, logger);
        var hc = new DailySessionSchedulerHealthCheck(state);

        await scheduler.StartAsync(CancellationToken.None);

        // Failure #1 -> Degraded
        await WaitUntilAsync(() => state.GetSnapshot().ConsecutiveFailures == 1 && time.PendingTimerCount == 1);
        Assert.True(state.GetSnapshot().IsDegraded);
        Assert.Equal(HealthStatus.Degraded, (await hc.CheckHealthAsync(new HealthCheckContext())).Status);

        // Advance >=60s covers exponential retry + jitter for #2 and #3
        time.Advance(TimeSpan.FromSeconds(10));
        await WaitUntilAsync(() => state.GetSnapshot().ConsecutiveFailures == 2 && time.PendingTimerCount == 1);
        Assert.Equal(HealthStatus.Degraded, (await hc.CheckHealthAsync(new HealthCheckContext())).Status);

        time.Advance(TimeSpan.FromSeconds(20));
        await WaitUntilAsync(() => state.GetSnapshot().ConsecutiveFailures == 3 && time.PendingTimerCount == 1);
        Assert.Equal(HealthStatus.Unhealthy, (await hc.CheckHealthAsync(new HealthCheckContext())).Status);

        // Iteration #4 succeeds (SystemNotConfigured) -> recovers health immediately
        time.Advance(TimeSpan.FromSeconds(60));
        await WaitUntilAsync(() => state.GetSnapshot().LastSuccessfulIterationAtUtc.HasValue && time.PendingTimerCount == 1);
        var recoveredSnap = state.GetSnapshot();
        Assert.Equal(0, recoveredSnap.ConsecutiveFailures);
        Assert.False(recoveredSnap.IsDegraded);
        Assert.Equal(HealthStatus.Healthy, (await hc.CheckHealthAsync(new HealthCheckContext())).Status);

        // Iteration #5 same SystemNotConfigured -> throttled (only 1 SystemNotConfigured warning logged)
        time.Advance(TimeSpan.FromSeconds(15));
        await WaitUntilAsync(() => state.GetSnapshot().TotalIterations >= 5 && time.PendingTimerCount == 1);
        await scheduler.StopAsync(CancellationToken.None);

        Assert.Single(logger.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("SystemSettings configuration is incomplete", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, e => e.Level == LogLevel.Information && e.Message.Contains("recovered after 3 failure(s)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scheduler_GracefulShutdownMidExecution_ExitsCleanlyWithoutFailure()
    {
        var time = new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 10, 5, 5, 0, TimeSpan.Zero));
        var state = new DailySessionSchedulerState();
        var logger = new CapturingLogger<DailySessionScheduler>();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var lifecycle = new DelegateLifecycleService(async ct =>
        {
            entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return new SessionRecoveryResult([], new SessionOpeningResult(SessionOpeningOutcome.BeforeOpeningWindow, new DateOnly(2026, 12, 10), null, 0), false);
        });

        using var scheduler = new DailySessionScheduler(
            new CountingScopeFactory(() => lifecycle),
            time,
            Options.Create(new DailySessionSchedulerOptions()),
            state,
            logger);

        await scheduler.StartAsync(CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
        await scheduler.StopAsync(CancellationToken.None);

        var snap = state.GetSnapshot();
        Assert.NotNull(snap.StoppedAtUtc);
        Assert.Equal(0, snap.ConsecutiveFailures);
        Assert.Equal("Stopped", snap.LastSafeOutcome);
    }

    [Fact]
    public void Api12Hardening_AuditSanitizerAndCancelledNeverSubmittedDrafts_EnforcedAccurately()
    {
        const string snakeAndEmbedded =
            """{"api_key":"k1","access-token":"t1","nested":["Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig","Server=localhost;Password=SuperSecret!;"],"exportContentHash":"sha256:ok"}""";

        var sanitized = AuditJsonSanitizer.Sanitize(snakeAndEmbedded);
        Assert.NotNull(sanitized);
        Assert.DoesNotContain("k1", sanitized);
        Assert.DoesNotContain("t1", sanitized);
        Assert.DoesNotContain("eyJhbGciOiJIUzI1NiJ9", sanitized);
        Assert.DoesNotContain("SuperSecret!", sanitized);
        Assert.Contains("sha256:ok", sanitized);

        Assert.Equal("[UNPARSEABLE_AUDIT_PAYLOAD]", AuditJsonSanitizer.Sanitize("not-json Password=leak"));
        Assert.Equal("[UNPARSEABLE_AUDIT_PAYLOAD]", AuditJsonSanitizer.Sanitize("\"raw secret string\""));

        // Never-submitted cancelled draft (SubmittedAtUtc == null) MUST NOT count as CancelledOrdersCount
        var d1 = new DateOnly(2026, 12, 10);
        var session = new ReportSessionRow(1, d1, DailySessionStatus.Closed, "مطعم", 5000m, 500m, 0m);
        var uDraftCancel = Guid.NewGuid();
        var uSubmittedCancel = Guid.NewGuid();

        ReportParticipantRow[] participants =
        [
            new(1, 1, d1, uDraftCancel, "Draft Canceller", true),
            new(2, 1, d1, uSubmittedCancel, "Submitted Canceller", true)
        ];

        ReportOrderRow[] orders =
        [
            new(10, 1, 1, d1, uDraftCancel, "Draft Canceller", OrderStatus.Cancelled, 1, 1, 3000m, SubmittedAtUtc: null),
            new(11, 2, 1, d1, uSubmittedCancel, "Submitted Canceller", OrderStatus.Cancelled, 1, 1, 3000m, SubmittedAtUtc: d1.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc))
        ];

        var page = ReportFinancialProjection.BuildEmployeeParticipation(
            [session],
            participants,
            orders,
            new Dictionary<int, IReadOnlyList<ReportApprovalRow>>(),
            new Dictionary<int, IReadOnlyList<OrderPaymentLedgerRow>>(),
            hasOutstandingExcessOnly: null,
            page: 1,
            pageSize: 10);

        Assert.Equal(0, Assert.Single(page.Items, i => i.UserId == uDraftCancel).CancelledOrdersCount);
        Assert.Equal(1, Assert.Single(page.Items, i => i.UserId == uSubmittedCancel).CancelledOrdersCount);
    }
}
