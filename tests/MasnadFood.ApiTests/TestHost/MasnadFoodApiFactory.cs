using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using MasnadFood.Api.Infrastructure.Health;

namespace MasnadFood.ApiTests.TestHost;

public sealed class MutableTestTimeProvider(DateTimeOffset initialUtc) : TimeProvider
{
    private sealed class DeterministicTimer : ITimer
    {
        private readonly MutableTestTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;

        public DateTimeOffset? DueAtUtc;
        public TimeSpan Period;
        public bool Disposed;

        public DeterministicTimer(
            MutableTestTimeProvider owner,
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
            ApplySchedule(dueTime, period);
        }

        public void ApplySchedule(TimeSpan dueTime, TimeSpan period)
        {
            Period = period;
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                DueAtUtc = null;
            }
            else
            {
                DueAtUtc = _owner.GetUtcNow() + (dueTime < TimeSpan.Zero ? TimeSpan.Zero : dueTime);
            }
        }

        public void Invoke() => _callback(_state);

        public bool Change(TimeSpan dueTime, TimeSpan period) =>
            _owner.ChangeTimer(this, dueTime, period);

        public void Dispose() => _owner.RemoveTimer(this);

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private readonly Lock _gate = new();
    private readonly List<DeterministicTimer> _timers = [];
    private DateTimeOffset _utcNow = initialUtc.ToUniversalTime();

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utcNow;
        }
    }

    public int PendingTimerCount
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count(t => !t.Disposed && t.DueAtUtc.HasValue);
            }
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        var timer = new DeterministicTimer(this, callback, state, dueTime, period);
        var fireImmediately = false;

        lock (_gate)
        {
            if (timer.DueAtUtc.HasValue && timer.DueAtUtc.Value <= _utcNow)
            {
                fireImmediately = true;
                if (timer.Period != Timeout.InfiniteTimeSpan && timer.Period > TimeSpan.Zero)
                {
                    timer.DueAtUtc = _utcNow + timer.Period;
                    _timers.Add(timer);
                }
                else
                {
                    timer.DueAtUtc = null;
                    _timers.Add(timer);
                }
            }
            else
            {
                _timers.Add(timer);
            }
        }

        if (fireImmediately)
        {
            ThreadPool.UnsafeQueueUserWorkItem(static t => t.Invoke(), timer, preferLocal: false);
        }

        return timer;
    }

    public void SetUtcNow(DateTimeOffset utcNow)
    {
        var target = utcNow.ToUniversalTime();
        List<DeterministicTimer> due;
        lock (_gate)
        {
            _utcNow = target;
            due = CollectDueTimersLocked(target);
        }

        foreach (var t in due)
        {
            t.Invoke();
        }
    }

    public void Advance(TimeSpan delta)
    {
        List<DeterministicTimer> due;
        lock (_gate)
        {
            _utcNow = _utcNow.Add(delta);
            due = CollectDueTimersLocked(_utcNow);
        }

        foreach (var t in due)
        {
            t.Invoke();
        }
    }

    private List<DeterministicTimer> CollectDueTimersLocked(DateTimeOffset now)
    {
        var due = new List<DeterministicTimer>();
        foreach (var t in _timers)
        {
            if (t.Disposed || !t.DueAtUtc.HasValue || t.DueAtUtc.Value > now)
            {
                continue;
            }

            due.Add(t);
            t.DueAtUtc = t.Period != Timeout.InfiniteTimeSpan && t.Period > TimeSpan.Zero
                ? now + t.Period
                : null;
        }

        return due;
    }

    private bool ChangeTimer(DeterministicTimer timer, TimeSpan dueTime, TimeSpan period)
    {
        lock (_gate)
        {
            if (timer.Disposed)
            {
                return false;
            }

            timer.ApplySchedule(dueTime, period);
            return true;
        }
    }

    private void RemoveTimer(DeterministicTimer timer)
    {
        lock (_gate)
        {
            timer.Disposed = true;
            timer.DueAtUtc = null;
            _timers.Remove(timer);
        }
    }
}

public sealed class FakeDatabaseReadinessChecker : IDatabaseReadinessChecker
{
    public bool IsReady { get; set; } = true;

    public Task<bool> IsReadyAsync(CancellationToken cancellationToken) =>
        Task.FromResult(IsReady);
}

public sealed class MasnadFoodApiFactory(
    string environmentName = "Development",
    bool rateLimitingEnabled = false,
    int generalPermitLimit = 120,
    int loginPermitLimit = 10,
    bool initialReady = true,
    bool includeTestControllers = true,
    bool requireHttpsForSensitiveEndpoints = false,
    int maxFailedAccessAttempts = 5,
    int defaultLockoutSeconds = 900,
    int accessTokenLifetimeMinutes = 60,
    int clockSkewSeconds = 30,
    string? connectionStringOverride = null,
    MutableTestTimeProvider? customTimeProvider = null,
    Action<IServiceCollection>? extraServices = null,
    bool schedulerEnabled = false,
    int schedulerPollingIntervalSeconds = 15,
    int schedulerFailureRetryInitialSeconds = 5,
    int schedulerFailureRetryMaximumSeconds = 60) : WebApplicationFactory<Program>
{
    public const string TestConnectionString =
        "Server=localhost;Database=MasnadFood_Test;Trusted_Connection=True;TrustServerCertificate=True;";

    // Deterministic non-production test-only secrets (at least 32 UTF-8 bytes each and distinct).
    public const string TestSigningKey =
        "TestOnly_JwtSigningKey_MasnadFood_API05_9f8e7d6c5b4a3210!";

    public const string TestFingerprintKey =
        "TestOnly_FingerprintKey_MasnadFood_API05_1234567890ABCDEF!";

    public const string TestIssuer = "MasnadFood.Api";
    public const string TestAudience = "MosnadFood.Web";

    public FakeDatabaseReadinessChecker ReadinessChecker { get; } = new() { IsReady = initialReady };

    public MutableTestTimeProvider Time { get; } =
        customTimeProvider ?? new MutableTestTimeProvider(new DateTimeOffset(2026, 12, 6, 7, 0, 0, TimeSpan.Zero));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environmentName);

        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionStringOverride ?? TestConnectionString);
        builder.UseSetting("Api:EnableHttpsRedirection", "false");
        builder.UseSetting("Api:RequireHttpsForSensitiveEndpoints", requireHttpsForSensitiveEndpoints.ToString());
        builder.UseSetting("RateLimiting:Enabled", rateLimitingEnabled.ToString());
        builder.UseSetting("RateLimiting:GeneralPermitLimit", generalPermitLimit.ToString());
        builder.UseSetting("RateLimiting:GeneralWindowSeconds", "60");
        builder.UseSetting("RateLimiting:GeneralQueueLimit", "0");
        builder.UseSetting("RateLimiting:LoginPermitLimit", loginPermitLimit.ToString());
        builder.UseSetting("RateLimiting:LoginWindowSeconds", "60");
        builder.UseSetting("RateLimiting:LoginQueueLimit", "0");
        builder.UseSetting("Jwt:Issuer", TestIssuer);
        builder.UseSetting("Jwt:Audience", TestAudience);
        builder.UseSetting("Jwt:SigningKey", TestSigningKey);
        builder.UseSetting("Jwt:TokenVersionFingerprintKey", TestFingerprintKey);
        builder.UseSetting("Jwt:AccessTokenLifetimeMinutes", accessTokenLifetimeMinutes.ToString());
        builder.UseSetting("Jwt:ClockSkewSeconds", clockSkewSeconds.ToString());
        builder.UseSetting("IdentitySecurity:MaxFailedAccessAttempts", maxFailedAccessAttempts.ToString());
        builder.UseSetting("IdentitySecurity:DefaultLockoutSeconds", defaultLockoutSeconds.ToString());
        builder.UseSetting("DailySessionScheduler:Enabled", schedulerEnabled.ToString());
        builder.UseSetting("DailySessionScheduler:PollingIntervalSeconds", schedulerPollingIntervalSeconds.ToString());
        builder.UseSetting("DailySessionScheduler:FailureRetryInitialSeconds", schedulerFailureRetryInitialSeconds.ToString());
        builder.UseSetting("DailySessionScheduler:FailureRetryMaximumSeconds", schedulerFailureRetryMaximumSeconds.ToString());

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Time);

            services.RemoveAll<IDatabaseReadinessChecker>();
            services.AddSingleton<IDatabaseReadinessChecker>(ReadinessChecker);

            if (includeTestControllers)
            {
                services.AddControllers()
                    .AddApplicationPart(typeof(DiagnosticTestController).Assembly);
            }

            extraServices?.Invoke(services);
        });
    }
}
