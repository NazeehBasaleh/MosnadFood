# Mosnad Food — Final Backend Review & Production Readiness Assessment (API-14)

## 1. Verified Implementation Baseline

| Category | Expected Baseline | Observed Verified Value | Status |
| :--- | :---: | :---: | :--- |
| Shared DTOs (`MasnadFood.Core/Contracts`) | `79` | **`79`** (`public sealed record`) | Exact Match |
| Primary Entities (`MasnadFood.Core/Entities`) | `12` | **`12`** | Exact Match |
| Application & Identity Tables (`MasnadFood_Test`) | `17` | **`17`** (`sys.tables`) | Exact Match |
| Foreign Keys (All Trusted & Enabled) | `20` | **`20`** (`0` untrusted) | Exact Match |
| Non-PK Indexes | `27` | **`27`** | Exact Match |
| CHECK Constraints (All Trusted & Enabled) | `54` | **`54`** (`0` untrusted) | Exact Match |
| `RowVersion` Concurrency Columns | `4` | **`4`** | Exact Match |
| EF Core Applied Migrations | `3` | **`3`** (`0` pending model changes) | Exact Match |
| Production Controllers / Endpoints | `12` / `53` | **`12`** / **`53`** (OpenAPI & `EndpointDataSource` verified) | Exact Match |
| NuGet Vulnerable / Production Deprecated | `0` / `0` | **`0`** / **`0`** (`xunit 2.9.3` legacy in test projects only) | Verified |

---

## 2. State Machines Verified

- **`DailySessionStatus`:** `Scheduled` (1) -> `Open` (2) -> `Closed` (3) -> `Exported` (4) -> `Completed` (5) (Normal `AD-10`), OR `Closed` (3) -> `Completed` (5) (`ZeroOrder`, `AD-07`). No backward transitions permitted.
- **`OrderStatus`:** `Draft` (1) -> `PendingApproval` (2) / `Confirmed` (3); `PendingApproval` (2) -> `Confirmed` (3) / `Rejected` (4); `Draft`/`PendingApproval`/`Confirmed`/`Rejected` -> `Cancelled` (5) (while uncollected and inside open window); `Rejected`/`Cancelled`/`PendingApproval`/`Confirmed` -> revised (`OrderRevision++`) before cutoff (`AD-04`).
- **`ExcessPaymentStatus` (Calculated):** `null` for non-`Confirmed` (`FIN-16`), `NotRequired` when `EmployeeShare == 0`, `Unpaid` when active un-reversed collection is absent, `Paid` when active collection matches `OrderRevision` & `EmployeeShare`.

---

## 3. Canonical Lock Hierarchy Audit

Audited all `55` `sp_getapplock` acquisition call sites across API services:
1. `ActiveAdminMembership` -> 2. `SystemSettings` -> 3. `UserSecurity:{userId:D}` (lexicographic) -> 3.5. `OperationId:{opId:D}` -> 4. `DailySession:{yyyy-MM-dd}` (chronological) -> 5. `MenuCatalog`.
Zero lock-order inversions found. Note: application locks prevent logical inter-service races but do not rule out all low-level SQL index/page lock contention under high burst load (standard SQL `ReadCommitted` locking still applies).

---

## 4. Measured Performance (`MasnadFood_Test` Local Benchmark)

Measured via `FinalBackendReadinessTests.RepresentativePerformanceBenchmark_WarmLatenciesP95AndZeroErrors`:

| Operation | Cold Latency | Warm Median | Warm P95 | Error Rate |
| :--- | :---: | :---: | :---: | :---: |
| `POST /api/v1/auth/login` | `95.0 ms` | `73.0 ms` | `125.1 ms` | `0%` |
| `GET /api/v1/food-items/menu` | `38.2 ms` | `8.2 ms` | `19.1 ms` | `0%` |
| `GET /api/v1/daily-sessions/current` | `83.3 ms` | `10.7 ms` | `22.9 ms` | `0%` |
| `GET /api/v1/orders/my-today` | `42.4 ms` | `12.3 ms` | `19.0 ms` | `0%` |
| `POST /api/v1/orders/my-today/submit` | `49.3 ms` | — | — | `0%` |
| `POST /api/v1/approvals/{id}/approve` | `225.6 ms` | — | — | `0%` |
| `GET /api/v1/daily-sessions/{id}/export/pdf` | `406.1 ms` | `46.8 ms` | `66.0 ms` | `0%` |
| `GET /api/v1/reports/daily-financial` | `88.2 ms` | `18.1 ms` | `27.7 ms` | `0%` |
| `GET /api/v1/reports/period-financial` (`366` days) | `656.9 ms` | `102.1 ms` | `113.8 ms` | `0%` |
| `GET /api/v1/audit-logs` (`pageSize=20`) | `110.6 ms` | `8.7 ms` | `14.8 ms` | `0%` |

*(Local single-machine SQL Server benchmark; not external production capacity certification.)*

---

## 5. Findings Summary & Severity Classification

| Severity | Finding | Status & Action |
| :--- | :--- | :--- |
| **High** | Plaintext SQL credentials historically committed in Git (`eb5036f`: `appsettings.json` & `ApplicationDbContextFactory.cs`) | Working tree fixed (`appsettings.json` cleared, credential moved to local User Secrets, `FallbackConnection = null`). **Requires owner SQL password rotation before go-live.** |
| **Medium** | Scheduler stalled mid-iteration without raising exceptions wouldn't trigger unhealthy status | **Fixed & Verified** in `DailySessionSchedulerHealthCheck` (`staleThreshold = max(120s, 4 * Poll)`). |
| **Medium** | Remote DB (`db85388`) has `3` migrations applied (`APPLIED=3`) but `0` seeded Roles/Settings/Admin (`ROLES=0, SETTINGS=0, USERS=0`) | **Documented Operational Pre-req:** Execute seeding & CLI `bootstrap-admin` before production traffic. |
| **Medium** | Hosting requirement: `BackgroundService` pauses if IIS App Pool idles or sleeps | **Documented:** Configure IIS `AlwaysRunning` + `Idle Time-out = 0` or run as Windows Service / `systemd` / Docker. |
| **Low** | Arabic PDF `/ToUnicode` glyph extraction partial under `SkiaSharp` + `Topten.RichTextKit`; missing future-date enum distinction (`MissingSession`); `xunit 2.9.3` legacy in test projects | Documented cleanly without breaking API contracts or approved design. |

---

## 6. Final Release-Readiness Verdict

1. **Backend Functional Readiness:** **GO** — All 53 endpoints, scheduler automation, financial calculations, PDF export, and reports operate consistently.
2. **Automated Testing Readiness:** **GO** — Full build clean (`0` warnings/errors), **286 total tests pass** (`32` Contract + `152` ApiTests + `102` DatabaseTests).
3. **Security Readiness:** **CONDITIONAL GO** — Application controls verified clean (`0` vulnerable NuGet packages); requires **remote DB credential rotation** prior to go-live due to historical commit `eb5036f`.
4. **Database Readiness:** **CONDITIONAL GO** — Local `MasnadFood_Test` & `MasnadFood_Dev` schemas & baselines verified (`17` tables, `54` trusted CHECKs, `0` pending EF changes); remote `db85388` requires **initial seeding & admin bootstrap** plus least-privilege runtime DB principal setup.
5. **Production Deployment Readiness:** **CONDITIONAL GO** — Pending operator execution of credential rotation, production env vars/JWT keys, DB seeding/bootstrap, least-privilege SQL permissions, and continuous-process hosting (`AlwaysRunning` / Service / Container).
6. **Frontend Integration Readiness (`MosnadFood.Web`):** **GO** — Contracts, OpenAPI spec, error catalog, RTL/YER specs, and SCSS `--mf-*` design system are documented and ready for API-15 / Frontend phase.
