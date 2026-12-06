namespace MasnadFood.Api.Infrastructure.BackgroundJobs;

public sealed record DailySessionSchedulerSnapshot(
    bool Enabled,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? StoppedAtUtc,
    DateTimeOffset? LastIterationStartedAtUtc,
    DateTimeOffset? LastIterationCompletedAtUtc,
    DateTimeOffset? LastSuccessfulIterationAtUtc,
    long TotalIterations,
    int ConsecutiveFailures,
    DateTimeOffset? LastFailureAtUtc,
    string? LastSafeOutcome,
    string? LastFailureCategory,
    bool IsDegraded);

/// <summary>
/// Thread-safe in-memory operational state store for <see cref="DailySessionScheduler"/>.
/// Never persists business heartbeats to SQL Server and never exposes exception messages or secrets.
/// </summary>
public sealed class DailySessionSchedulerState
{
    private readonly Lock _gate = new();

    private bool _enabled = true;
    private DateTimeOffset? _startedAtUtc;
    private DateTimeOffset? _stoppedAtUtc;
    private DateTimeOffset? _lastIterationStartedAtUtc;
    private DateTimeOffset? _lastIterationCompletedAtUtc;
    private DateTimeOffset? _lastSuccessfulIterationAtUtc;
    private long _totalIterations;
    private int _consecutiveFailures;
    private DateTimeOffset? _lastFailureAtUtc;
    private string? _lastSafeOutcome;
    private string? _lastFailureCategory;

    public void RecordStarted(bool enabled, DateTimeOffset utcNow)
    {
        lock (_gate)
        {
            _enabled = enabled;
            _startedAtUtc = utcNow;
            _stoppedAtUtc = null;
            _lastSafeOutcome = enabled ? "Started" : "Disabled";
        }
    }

    public void RecordIterationStarted(DateTimeOffset utcNow)
    {
        lock (_gate)
        {
            _lastIterationStartedAtUtc = utcNow;
            _totalIterations++;
        }
    }

    public void RecordIterationSucceeded(DateTimeOffset utcNow, string safeOutcome)
    {
        lock (_gate)
        {
            _lastIterationCompletedAtUtc = utcNow;
            _lastSuccessfulIterationAtUtc = utcNow;
            _consecutiveFailures = 0;
            _lastFailureCategory = null;
            _lastSafeOutcome = safeOutcome;
        }
    }

    public void RecordIterationFailed(DateTimeOffset utcNow, string safeOutcome, string failureCategory)
    {
        lock (_gate)
        {
            _lastIterationCompletedAtUtc = utcNow;
            _lastFailureAtUtc = utcNow;
            _consecutiveFailures++;
            _lastFailureCategory = failureCategory;
            _lastSafeOutcome = safeOutcome;
        }
    }

    public void RecordStopped(DateTimeOffset utcNow)
    {
        lock (_gate)
        {
            _stoppedAtUtc = utcNow;
            _lastSafeOutcome = "Stopped";
        }
    }

    public DailySessionSchedulerSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return new DailySessionSchedulerSnapshot(
                Enabled: _enabled,
                StartedAtUtc: _startedAtUtc,
                StoppedAtUtc: _stoppedAtUtc,
                LastIterationStartedAtUtc: _lastIterationStartedAtUtc,
                LastIterationCompletedAtUtc: _lastIterationCompletedAtUtc,
                LastSuccessfulIterationAtUtc: _lastSuccessfulIterationAtUtc,
                TotalIterations: _totalIterations,
                ConsecutiveFailures: _consecutiveFailures,
                LastFailureAtUtc: _lastFailureAtUtc,
                LastSafeOutcome: _lastSafeOutcome,
                LastFailureCategory: _lastFailureCategory,
                IsDegraded: _enabled && _consecutiveFailures > 0);
        }
    }
}
