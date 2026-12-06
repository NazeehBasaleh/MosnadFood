# Mosnad Food — API-08: Orders & Budget Services Documentation

## 1. Overview

This module implements daily employee lunch ordering, server-authoritative budget enforcement, historical price/budget snapshot isolation, atomic order revisions and cancellations, personal order history, and administrative order filtering inside `MasnadFood.Api`.

Total registered production controller routes after API-08: **37** (`Health`: 2, `Auth`: 4, `Employees`: 6, `SystemSettings`: 2, `FoodCategories`: 4, `FoodItems`: 8, `DailySessions`: 3, `Orders`: 8).

## 2. Implemented API-07 Corrections

1. **Authoritative Time & Midnight Rollover Hardening (`DailySessionLifecycleService`, `SameDayEligibilityService`, `OrdersService`)**:
   - Re-reads `Asia/Aden` company time via `TimeProvider` **after** acquiring transaction locks (`DailySession:{date}`).
   - Automatically rolls back and retries once on the next `BusinessDate` lock if a midnight rollover occurs while waiting for locks.
2. **Fail-Closed Financial Ledger Projection (`DailySessionFinancialProjection`, `DailySessionsService`, `OrderFinancialProjection`)**:
   - Unified `OrderPayment` ledger verification in shared `OrderPaymentLedgerEvaluator` (`MasnadFood.Api/Features/Orders/OrderFinancialProjection.cs`).
   - Sessions with inconsistent ledgers zero out partial collected totals (`TotalCollectedExcess = 0m`) and cause `DailySessionsService` (`GetPagedAsync`, `GetByIdAsync`), `OrderQueryService`, and `DailySessionFinancialProjection` / `OrderFinancialProjection` callers to fail closed with `409 Conflict` (`FINANCIAL_LEDGER_INCONSISTENT`).
3. **Isolated Test Fixture Cleanup (`SqlServerAuthTestHelper`, `MasnadFood.DatabaseTests/Program.cs`)**:
   - Snapshots pre-existing `SystemSettings` rows before modification/deletion and restores them on `DisposeAsync` (or restores seeded baseline settings/roles via `DatabaseSeeder`) so `MasnadFood_Test` retains `Roles = 2` and `Settings = 1` without disrupting missing-settings tests.
4. **Overdue Scheduled Session Operational Status (`OrderingWindowEvaluator`, `DailySessionLifecycleService`)**:
   - Maps `DailySessionStatus.Scheduled` when `localTime >= ClosingTime` to `SessionOperationalStatus.MissedSession` (never `NotStarted`).
   - Marks `TodayIsMissedSession = true` on startup recovery for overdue `Scheduled` sessions without fabricating `OpenedAtUtc` or `DailyParticipant` rows.
5. **Account-Level Transactional Security Coordination (`AppLockHelper`, `AdminActorValidator` / `IUserSecurityValidator`, `AuthService`, `EmployeesService`, `SystemSettingsService`, `FoodCategoriesService`, `FoodItemsService`, `OrdersService`)**:
   - Canonical deadlock-free SQL Server `sp_getapplock` hierarchy (`1 < 2 < 3 < 4 < 5`):
     1. `MasnadFood:ActiveAdminMembership`
     2. `MasnadFood:SystemSettings`
     3. `MasnadFood:UserSecurity:{userId:D}` (lexicographically ordered when locking multiple accounts)
     4. `MasnadFood:DailySession:{yyyy-MM-dd}` (chronologically ordered when multiple dates)
     5. `MasnadFood:MenuCatalog`
   - `AuthService.ChangePasswordAsync`, `AuthService.LogoutAsync`, and admin user mutations (`EmployeesService`) acquire `Exclusive` `UserSecurity` locks; actor/order operations acquire `Shared` `UserSecurity` locks and revalidate active status, `MustChangePassword`, role membership, and live `"tv"` token-version fingerprint inside the transaction.

## 3. Budget Calculation & Ledger Projection

- **`BudgetCalculator`** (`MasnadFood.Api/Features/Orders/BudgetCalculator.cs`):
  - Uses strictly historical `DailySession.BasicBudget` and `DailySession.AllowedBudgetExcess` snapshots.
  - Evaluates all line totals and budget bounds with `checked` decimal arithmetic and explicit `decimal(18,2)` (`9,999,999,999,999,999.99m`) overflow protection.
  - Distinguishes `RequiresApproval` (`OrderTotal > BasicBudget`) and `ExceedsMaxLimit` (`OrderTotal > BasicBudget + AllowedBudgetExcess` -> `422 ORDER_EXCEEDS_MAX_LIMIT` with `BudgetLimitExceededErrorDetailDto`).
- **`OrderFinancialProjection`** (`MasnadFood.Api/Features/Orders/OrderFinancialProjection.cs`):
  - Populates `ProjectedEmployeeExcess` for all orders (`Math.Max(0, OrderTotal - BasicBudget)`).
  - Restricts `EmployeeShare` (confirmed collectible obligation) and `ExcessPaymentStatus` (`NotRequired`, `Unpaid`, `Paid`) strictly to `OrderStatus.Confirmed`; non-confirmed orders return `EmployeeShare = 0m` and `ExcessPaymentStatus = null`.
  - Omits internal `OrderPayment.OperationId` and payment notes/reasons from all employee and order contracts.

## 4. Orders Endpoints (`OrdersController`)

Base route: `/api/v1/orders`

| Method & Route | Policy | Behavior |
|---|---|---|
| `GET /api/v1/orders/my-today` | `ActiveEmployee` | Read-only evaluation of today's window, caller's order, and dynamic capability flags (`CanEditDraft`, `CanSubmit`, `CanReviseAndSubmit`, `CanCancel`). |
| `PUT /api/v1/orders/my-today` | `ActiveEmployee` | Creates or replaces today's `Draft` (allows empty draft), validates live menu availability/prices/budget, preserves snapshots, advances `Orders.RowVersion`. |
| `POST /api/v1/orders/my-today/submit` | `ActiveEmployee` | Submits non-empty `Draft`; re-checks live prices (`409 MENU_PRICE_CHANGED`), availability (`422 FOOD_ITEM_UNAVAILABLE`), and budget -> `Confirmed` or `PendingApproval`. |
| `POST /api/v1/orders/my-today/revise` | `ActiveEmployee` | Atomically revises `PendingApproval`, `Confirmed`, `Rejected`, or `Cancelled` orders; preserves `OrderRevision = 1` on first submit of cancelled never-submitted draft, avoids bumping revision/invalidating approvals on identical active payloads, increments `OrderRevision` cleanly on material changes or previously-submitted resubmissions, preserves historical `OrderApproval` rows. |
| `POST /api/v1/orders/my-today/cancel` | `ActiveEmployee` | Cancels open-window non-cancelled order while preserving `SubmittedAtUtc` (null vs non-null distinction) and historical items/approvals. |
| `GET /api/v1/orders/my-history` | `ActiveEmployee` | Paged caller-scoped order history (`fromDate`, `toDate`, `status`) ordered deterministically (`BusinessDate DESC, Id DESC`). |
| `GET /api/v1/orders/{id:int}` | `ActiveEmployee` | Detailed order view for owning user or `Admin`; rejects cross-employee access with `403 AUTH_RESOURCE_FORBIDDEN`. |
| `GET /api/v1/orders` | `AdminOnly` | Paged administrative order search (`dailySessionId`, `businessDate`, `status`, `userId`, `requiresApprovalOnly`, `excessPaymentStatus`). |

## 5. Verification Summary

- Solution Build (`MasnadFood.slnx`): `0` warnings, `0` errors.
- `MasnadFood.ContractTests`: `32 / 32` passed.
- `MasnadFood.ApiTests` (including `BudgetCalculatorTests` and SQL Server `OrdersIntegrationTests`): `67 / 67` passed.
- `MasnadFood.DatabaseTests`: `102 / 102` passed against `MasnadFood_Test` (with baseline `Roles = 2, Settings = 1` cleanly preserved, and `MasnadFood_Dev` untouched).
