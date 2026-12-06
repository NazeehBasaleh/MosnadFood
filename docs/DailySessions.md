# Mosnad Food — Daily Lunch Sessions Reference

## 1. Scope & Design Overview

Daily lunch sessions represent independent workday ordering windows in `Asia/Aden` (`BR-37`). Sessions capture immutable historical snapshots (`BasicBudget`, `AllowedBudgetExcess`, `OpeningTime`, `ClosingTime`, `RestaurantName`) when opened without foreign-key coupling to `SystemSettings` (`Id = 1`).

Automatic session opening, closing, and overdue recovery execute internally via `DailySessionLifecycleService` and `DailySessionScheduler` (`BackgroundService`) — **manual open/close HTTP endpoints are intentionally omitted**.

---

## 2. Public REST Endpoints (`DailySessionsController` — 8 Endpoints)

| Method | Route | Policy | Response | Purpose |
| :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/daily-sessions/current` | `AuthenticatedActiveUser` | `CurrentDailySessionDto` | Evaluates live window (`OpeningTime <= LocalTime < ClosingTime`), eligibility, and caller's order status cleanly without writes. |
| `GET` | `/api/v1/daily-sessions` | `AdminOnly` | `PagedResponseDto<DailySessionSummaryDto>` | Paginated list of persisted sessions filtered by `FromDate`, `ToDate`, `Status` with financial totals. Never fabricates missing dates. |
| `GET` | `/api/v1/daily-sessions/{id:int}` | `AdminOnly` | `DailySessionDetailDto` | Complete session breakdown, order status counts, financial totals, delivery fee, workflow capability flags, and `RowVersion`. |
| `GET` | `/api/v1/daily-sessions/{id:int}/collections` | `AdminOnly` | `DailySessionCollectionsDto` | Paginated confirmed employee excess collection status (`NotRequired`, `Unpaid`, `Paid`), active payment IDs, and action flags. |
| `GET` | `/api/v1/daily-sessions/{id:int}/export/preview` | `AdminOnly` | `DailySessionExportPreviewDto` | Preview of confirmed aggregated restaurant line items and export readiness (`CanExport`, `ExportBlockedReason`). |
| `POST` | `/api/v1/daily-sessions/{id:int}/export` | `AdminOnly` | `application/pdf` | Transitions `Closed -> Exported` atomically after snapshot/approval gate checks (`BR-53`) and returns the rendered Arabic RTL PDF (`Cache-Control: no-store`). |
| `GET` | `/api/v1/daily-sessions/{id:int}/export/pdf` | `AdminOnly` | `application/pdf` | Re-renders and downloads the historical restaurant PDF for `Exported` or normal `Completed` sessions. |
| `POST` | `/api/v1/daily-sessions/{id:int}/complete` | `AdminOnly` | `DailySessionDetailDto` | Transitions `Exported -> Completed` (`Normal`, `AD-10`, `FIN-11`) or `Closed -> Completed` (`ZeroOrder`, `AD-07`). |

---

## 3. Window Evaluation & Same-Day Eligibility

- **`OrderingWindowEvaluator`** inspects live `SystemSettings`, `DailySessions` (`BusinessDate`), caller `IsActive`/`MustChangePassword`, and `DailyParticipants`:
  - Returns `SessionOperationalStatus`: `SystemNotConfigured`, `NotStarted`, `Open`, `Closed`, `MissingSessionInsideWindow`, `MissedSession`, `Exported`, `Completed`, or `EmployeeNotEligible`.
- **Same-Day Eligibility (`AD-06`):** `DailyParticipant` snapshots are created at session opening (`DailySessionLifecycleService`) for all active `Employee` and `Admin` users, and also dynamically by `SameDayEligibilityService` when an administrator creates or activates an employee while today's session is `Open` before `ClosingTime`. Order submission never creates participant rows dynamically.

---

## 4. Internal Lifecycle & Financial Projection Components

- **`DailySessionLifecycleService` (`IDailySessionLifecycleService`):**
  - `OpenTodaySessionAsync`: Acquires `SystemSettings` -> `DailySession:{date}` Exclusive locks, re-reads `Asia/Aden` time after lock acquisition, verifies configuration readiness & `[OpeningTime, ClosingTime)`, creates or transitions `Scheduled -> Open`, inserts `DailyParticipants`, and writes `DailySessionAutoOpened` (`AuditActorType.System`).
  - `CloseSessionForDateAsync` / `CloseOverdueOpenSessionsAsync` / `ReconcileStartupAsync`: Closes overdue `Open` sessions after `ClosingTime` or past dates atomically (`DailySessionAutoClosed`, `AuditActorType.System`) while preserving `Draft`, `PendingApproval`, and `Confirmed` orders untouched.
- **`DailySessionFinancialProjection`:** Computes confirmed meal/company/excess/collected/outstanding totals, fails closed (`409 FINANCIAL_LEDGER_INCONSISTENT`) on approval or payment ledger anomalies, and computes advisory workflow flags (`CanExport`, `CanCompleteNormal`, `CanCompleteZeroOrder`).
