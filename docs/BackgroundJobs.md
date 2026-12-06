# Mosnad Food — API-13: Automatic Daily Session Scheduler & Background Jobs

## 1. Scheduler Architecture Overview

`DailySessionScheduler` is implemented using the native ASP.NET Core `BackgroundService` infrastructure (`Microsoft.Extensions.Hosting`) with zero external scheduling frameworks (no Hangfire, Quartz.NET, Redis, or message brokers).

Core components under [Infrastructure/BackgroundJobs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/BackgroundJobs/DailySessionScheduler.cs):

| Component | Lifetime | Responsibility |
| :--- | :--- | :--- |
| `DailySessionSchedulerOptions` | Options (`IOptions<T>`) | Bounded polling and failure retry intervals validated on startup (`ValidateDataAnnotations().ValidateOnStart()`). |
| `DailySessionSchedulerState` | Singleton | Thread-safe in-memory health/outcome tracking using `System.Threading.Lock` (no database heartbeat writes). |
| `DailySessionScheduler` | Hosted `BackgroundService` | Single non-overlapping execution loop creating a fresh `IServiceScope` per tick and delegating to `IDailySessionLifecycleService`. |
| `DailySessionSchedulerHealthCheck` | HealthCheck (`IHealthCheck`) | Reports `Healthy`, `Degraded` (1–2 transient failures), or `Unhealthy` (`>= 3` consecutive failures) using non-confidential metadata. |

Business transitions (`OpenTodaySessionAsync`, `CloseOverdueOpenSessionsAsync`, `CloseSessionForDateAsync`, `ReconcileStartupAsync`) remain consolidated inside [DailySessionLifecycleService.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Features/DailySessions/DailySessionLifecycleService.cs) with zero duplication.

---

## 2. Configuration Options & Defaults

Configured in [appsettings.json](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/appsettings.json):

```json
{
  "DailySessionScheduler": {
    "Enabled": true,
    "PollingIntervalSeconds": 15,
    "FailureRetryInitialSeconds": 5,
    "FailureRetryMaximumSeconds": 60
  }
}
```

- `PollingIntervalSeconds`: `1..3600` (default `15`).
- `FailureRetryInitialSeconds`: `1..300` (default `5`), validated `<= FailureRetryMaximumSeconds`.
- `FailureRetryMaximumSeconds`: `1..3600` (default `60`).
- **No Schedule Duplication:** Business `OpeningTime` and `ClosingTime` remain strictly owned by `SystemSettings` (`Id = 1`) and immutable `DailySession` snapshots — never duplicated in `appsettings.json`.

---

## 3. Polling Semantics, Timezone & Exact Boundary Rules

- **Authoritative Timezone (`BR-37`):** All ticks compute `BusinessDate`, `LocalTime`, and `UtcNow` exclusively from injected `TimeProvider` via [CompanyTimeZoneHelper.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Security/CompanyTimeZoneHelper.cs) in **`Asia/Aden`** (never `DateTime.Now`).
- **Exact Window Check (`OpeningTime <= LocalTime < ClosingTime`):**
  - Before `OpeningTime`: session does not open (`BeforeOpeningWindow`).
  - At or after `OpeningTime` and strictly before `ClosingTime`: opens `DailySession` with immutable snapshots (`BasicBudget`, `AllowedBudgetExcess`, `OpeningTime`, `ClosingTime`, `RestaurantName`) and creates `DailyParticipant` rows for active `Employee` and `Admin` accounts.
  - At or after `ClosingTime`: opening is denied (`AfterClosingWindow`); any `Open` session whose `ClosingTime` has passed transitions atomically to `Closed`.
- **Bounded Operational Delay vs Strict Cutoff Enforcement:** Polling every `15s` bounds automatic open/close latency under normal load without claiming millisecond-exact OS timer preemption. Even if a session row temporarily remains `Open` for a few seconds past `ClosingTime` before the next tick, [OrdersService.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Features/Orders/OrdersService.cs#L518-L524) independently rejects mutations when `localTime >= session.ClosingTime` (`409 ORDER_CUTOFF_PASSED`).

---

## 4. Startup Reconciliation & Downtime Recovery

Upon host startup, `DailySessionScheduler` executes startup reconciliation cleanly via `ReconcileStartupAsync` without blocking Kestrel HTTP startup synchronously:

1. **Close Overdue `Open` Sessions:** Queries only `Status == Open` rows past `BusinessDate < currentBusinessDate` or `ClosingTime <= localTime` in chronological order, closing each via `CloseSessionForDateAsync` with the actual current closing timestamp while leaving `Draft`, `PendingApproval`, and `Confirmed` orders intact.
2. **Open Today Inside Window:** If restarted during `[OpeningTime, ClosingTime)` and today's session has not opened, opens using live `SystemSettings` and current UTC timestamp.
3. **Missed Days Past Cutoff:** If restarted at or after `ClosingTime` without an opened session (or with a stale `Scheduled` row), never fabricates historical sessions or retroactively builds historical participant rosters (`MissedSession`).
4. **Incomplete `SystemSettings`:** If required fields (`RestaurantName`, `AllowedBudgetExcess`, `OpeningTime`) are missing or invalid, skips session creation safely without fabricating values and re-evaluates dynamically in subsequent ticks.
5. **Immutable Active Snapshots:** Once a session transitions to `Open`, subsequent `SystemSettings` changes only affect future sessions — never the currently open session.

---

## 5. Multi-Instance Safety & Transactional Locking

Multiple API instances may run concurrently against the same SQL Server database without distributed leader election overhead:

- Every transition runs inside `IsolationLevel.ReadCommitted` acquiring canonical `sp_getapplock` Exclusive locks in strict hierarchy order (`SystemSettings (2)` -> `DailySession:{yyyy-MM-dd} (4)` in [AppLockHelper.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Persistence/AppLockHelper.cs)), plus SQL uniqueness constraints (`UX_DailySessions_BusinessDate`, `UX_DailyParticipants_DailySessionId_UserId`).
- Authoritative company time (`CompanyTimeZoneHelper.GetAuthoritativeCompanyNow`) is **re-read after acquiring transaction locks** (`OpenTodaySessionAsync` retries once on midnight rollover) so lock waits cannot stamp stale dates or stale open transitions past cutoff.
- If Instance A opens or closes a session first, Instance B observes `AlreadyOpen` or `AlreadyClosed` inside the lock and emits **zero** duplicate rows or duplicate `AuditLog` entries (`DailySessionAutoOpened`, `DailySessionAutoClosed`, actor `AuditActorType.System`).

---

## 6. Retry, Failure Handling, Logging & Health Semantics

- **Fresh DI Scope Per Tick:** Each tick creates and disposes `await using var scope = scopeFactory.CreateAsyncScope()`. No busy-loop occurs, and iterations never overlap.
- **Transient vs Unexpected Failures:** `SqlException`, `DbException`, `TimeoutException`, transaction lock timeouts, and non-shutdown cancellations trigger bounded exponential backoff (`5s -> 10s -> 20s -> 40s -> 60s` max + up to `10%` bounded jitter) using `Task.Delay(delay, timeProvider, stoppingToken)`.
- **Throttled Structured Logging:** State transitions (`Opened`, `Closed`, startup reconciliation, recovery after failures, `SystemNotConfigured`, `MissedSession`) log at `Information`/`Warning` once per state transition (no per-15s log spam; steady ticks emit `Debug` only on outcome change). Secrets, tokens, connection strings, and employee PII are never logged.
- **Health Endpoints vs Internal HealthCheck:**
  - `GET /api/v1/health/live` remains completely independent of SQL Server and scheduler state (avoids container restart loops).
  - `GET /api/v1/health/ready` checks SQL Server connectivity via `SqlServerReadinessChecker` anonymously without exposing operational metadata.
  - `DailySessionSchedulerHealthCheck` (`daily_session_scheduler`) exposes `Healthy` (running clean or intentionally `Enabled = false`), `Degraded` (`1..2` consecutive failures), and `Unhealthy` (`>= 3` consecutive failures) to ASP.NET Core `HealthCheckService`.
- **Graceful Shutdown:** Cancellation exits active waiting delays and rolls back uncommitted database work/locks cleanly while transitioning `DailySessionSchedulerState` to `Stopped` with `ConsecutiveFailures = 0`.

---

## 7. Measured Report Lock Contention Benchmark (`366` Days on SQL Server)

Verified via `SchedulerAndHostedIntegrationTests.ReportLockContentionBenchmark_366DayPeriodReport_MeasuresLatencyAndConcurrentMutations` against local SQL Server (`MasnadFood_Test`) with **365 `Completed` historical sessions (`365` confirmed orders) + 1 active `Open` session (`366` calendar days total)**:

- `ReportsService` acquires batched transaction-scoped `Shared` locks (`AppLockHelper.AcquireSharedTransactionLocksAsync`) only across **non-`Completed` sessions** (immutable finalized historical sessions skip `sp_getapplock` cleanly while keeping strict financial consistency).
- **Measured Result:**
  - Cold `366`-day `PeriodFinancialReport`: `706 ms`
  - Concurrent `366`-day report + `Order` mutation + `Scheduler` tick running simultaneously: `248 ms` total wall time (`OrderMutation = 248 ms`, `SchedulerIteration = 245 ms`)
- **Remaining Limitation:** Within a `366`-day window that contains many non-completed sessions (`Closed` without completion), `Shared` lock coordination still serializes with `Exclusive` mutations on those uncompleted dates for the ~250ms read duration; keeping daily sessions completed promptly minimizes active lock scope.

---

## 8. Production Hosting & Deployment Requirements

ASP.NET Core `BackgroundService` executes **only while the host process is actively running**:

| Environment | Operational Requirement |
| :--- | :--- |
| **IIS (Windows)** | Enable **Always Running** (`startMode="AlwaysRunning"`), install/configure **Application Initialization**, set App Pool **Idle Time-out = `0`**, and avoid frequent overlapping-only sleeps without startup warmup; otherwise an idle pool suspension stops polling until startup reconciliation runs on the next HTTP wake. |
| **Windows Service / systemd / Docker** | Recommended continuously running host models (`UseWindowsService()` / `systemd` `Restart=always` / dedicated container) with `GET /api/v1/health/live` and `/ready` configured carefully. |
| **Multi-Instance Cloud** | Safe to run multiple instances behind a load balancer due to SQL `sp_getapplock` + unique indexes; at least 1 instance must remain running continuously. |
| **Shared Hosting with Auto-Sleep** | Unsuitable without external uptime pingers because sleep suspends in-process timers (missed cutoffs recover on wake, never retroactively backfilled). |

---

## 9. Test Host Isolation & Execution Commands

- [MasnadFoodApiFactory.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/tests/MasnadFood.ApiTests/TestHost/MasnadFoodApiFactory.cs) explicitly disables the background scheduler (`schedulerEnabled = false`) in standard integration tests, and enhances `MutableTestTimeProvider` with deterministic `ITimer` dispatch (`Advance` / `SetUtcNow`) so hosted tests enable `schedulerEnabled: true` without wall-clock `Thread.Sleep` delays.

```powershell
# Run Scheduler unit and hosted SQL Server integration tests
dotnet test "tests/MasnadFood.ApiTests/MasnadFood.ApiTests.csproj" --filter "FullyQualifiedName~DailySessionSchedulerUnitTests|FullyQualifiedName~SchedulerAndHostedIntegrationTests" --verbosity normal
```
