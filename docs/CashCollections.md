# Mosnad Food — API-10: Cash Collection & Payment Reversal Services Documentation

## 1. Overview

This module implements the complete administrative cash excess collection and append-only compensating reversal workflow for confirmed employee lunch orders exceeding the session's `BasicBudget`.

Total registered production controller routes after API-10: **45** (`Health`: 2, `Auth`: 4, `Employees`: 6, `SystemSettings`: 2, `FoodCategories`: 4, `FoodItems`: 8, `DailySessions`: 4, `Orders`: 9, `Approvals`: 4, `OrderPayments`: 2).

## 2. API-09 Focused Review Corrections & Optimizations Included

1. **Authoritative Ordering-Window Enforcement on `CanCollect`**: `OrderFinancialProjection.Build(...)` now accepts explicit `orderingWindowEnded` evaluated dynamically from `TimeProvider` and `DailySession.ClosingTime` across `OrderQueryService`, `OrdersService`, `ApprovalsService`, `PaymentQueryService`, and `OrderPaymentsService`, guaranteeing `CanCollect == true` only when `DailySession.Status is Closed or Exported` **and** `orderingWindowEnded == true` (plus `Confirmed`, positive approved excess, consistent ledger, and no active collection).
2. **Strengthened `OrderPaymentLedgerEvaluator`**: Extended `OrderLedgerEvaluation` with `ActiveCollectionPaymentId`, added `expectedOrderId` validation, strict `Enum.IsDefined(TransactionType)`, positive `decimal(18,2)` bounds and scale validation, unique active collection enforcement, `Reversal.OccurredAtUtc >= OriginalCollection.OccurredAtUtc` temporal check, and fail-closed rejection on any non-zero/corrupted row even when net amounts appear balanced.
3. **Additional Concurrent Approval Regression Tests**: Added `Approvals_ConcurrentLifecycleAndSecurityRaces_EnforcedSafely` in `ApprovalsIntegrationTests` covering concurrent `Approve vs Cancel`, `Approve vs Close`, `Approve vs Logout`, and `Approve vs Deactivation`.
4. **Orphan-Free Test Tracking**: Moved `dbHelper.TrackUser` / `TrackSession` registrations before assertions in `DailySessionIntegrationTests` and added cascading cleanup for `AuditLogs` with `EntityType = N'OrderPayment'` in `SqlServerAuthTestHelper`.
5. **Optimized `OrderQueryService.GetAdminOrdersAsync` Filtering**: When filtering by `ExcessPaymentStatus`, evaluates lightweight `ConfirmedPaymentEvalCandidate` projections in batch before hydrating full item snapshots solely for the requested page.

## 3. Canonical Lock Hierarchy Extension & Transaction Safety

`AppLockHelper` extends the canonical transaction-scoped SQL Server `sp_getapplock` hierarchy with `AppLockResources.OperationId(Guid)` at rank **3.5**:

1. `ActiveAdminMembership` (1)
2. `SystemSettings` (2)
3. `UserSecurity` (3)
4. `OperationId` (3.5) — `MasnadFood:OperationId:{operationId:D}`
5. `DailySession` (4) — `MasnadFood:DailySession:{businessDate:yyyy-MM-dd}`
6. `MenuCatalog` (5)

Both `CollectOrderExcessAsync` and `ReverseOrderPaymentAsync` execute inside explicit `IsolationLevel.ReadCommitted` transactions acquiring `UserSecurity` (`Shared`) -> `OperationId` (`Exclusive`) -> `DailySession` (`Exclusive`), validating live acting administrator credentials/role/security stamp inside the transaction via `IAdminActorValidator`, advancing the parent `Order.RowVersion` via a genuine `Order.UpdatedAtUtc` modification, and atomically persisting `OrderPayment` + `AuditLog` (`OrderExcessCollected` / `OrderExcessCollectionReversed`).

## 4. Collection, Reversal & Recollection Rules

- **Cash Collection (`POST /api/v1/orders/{id:int}/collection`)**:
  - `AdminOnly`. Session must be `Closed` or `Exported` **and** `orderingWindowEnded == true` (`Open` -> `409 COLLECTION_WINDOW_NOT_ENDED`, `Scheduled`/`Completed` -> `409 INVALID_SESSION_STATE_TRANSITION`).
  - Verifies `ExpectedOrderRevision` (`409 ORDER_REVISION_CONFLICT`) and `OrderRowVersion` (`409 CONCURRENCY_CONFLICT`).
  - Requires `Order.Status == Confirmed` (`409 ORDER_NOT_CONFIRMED_FOR_COLLECTION`), `EmployeeShare > 0` (`409 ORDER_HAS_NO_EXCESS`), exact approved excess snapshot match and consistent ledger (`409 FINANCIAL_LEDGER_INCONSISTENT`), and no active collection (`409 EXCESS_ALREADY_COLLECTED`).
  - Strictly server-determines `Amount` (full exact `EmployeeShare`), `PerformedByUserId`, `OccurredAtUtc`, and `TransactionType = Collection`. No partial payments, edits, or deletions exist.
- **Collection Reversal (`POST /api/v1/order-payments/{id:int}/reverse`)**:
  - `AdminOnly`. Requires non-blank trimmed `Reason` (`400 REVERSAL_REASON_REQUIRED`, max 500 chars).
  - Target `OrderPayment` must exist (`404 PAYMENT_NOT_FOUND`), must be a `Collection` row (`409 PAYMENT_NOT_COLLECTION_TRANSACTION`), and must not already be reversed (`409 PAYMENT_ALREADY_REVERSED`).
  - Session must be `Closed` or `Exported` (`Completed` -> `409 REVERSAL_BLOCKED_AFTER_COMPLETION`, `Scheduled`/`Open` -> `409 INVALID_SESSION_STATE_TRANSITION`).
  - Inserts an append-only `Reversal` record referencing `ReversedPaymentId` with identical `OrderId`, `OrderRevision`, and `Amount`, restores order status to `Unpaid`, allows subsequent recollection (`C1 -> R1 -> C2`), and updates `Order.UpdatedAtUtc` (`RowVersion`).

## 5. `OperationId` Idempotency & Conflict Protection

- Every write command requires a non-empty `Guid OperationId`.
- Before mutating state (and again inside a `UX_OrderPayments_OperationId` unique-index `DbUpdateException` collision fallback), `OrderPaymentsService` looks up `OperationId` globally across all orders and sessions:
  - **Exact Replay (`IsIdempotentRetry = true`)**: Matched via `OrderPaymentCommandMatcher` on `(TransactionType, PerformedByUserId, OrderId, OrderRevision [for Collection], ReversedPaymentId [for Reversal], trimmed Note/Reason)`. Returns the original committed `Transaction` (with current `IsReversed` and `CanReverse`) paired with **live** order financial state and `CanCollect`/`CanReverse` capabilities—even if `OrderRowVersion` is now stale, the collection was later reversed, or the session later transitioned to `Completed`.
  - **Conflicting Reuse**: Any mismatch (different actor admin, target order/payment, revision, operation type, or trimmed note/reason) or reuse across sessions throws `409 OPERATION_ID_CONFLICT` without exposing another administrator's payload.

## 6. Financial Integrity, Privacy & Read Queries

- **Privacy**: Employee order endpoints (`GET /api/v1/orders/my-today`, `GET /api/v1/orders/my-history`, `GET /api/v1/orders/{id}`) expose `OrderFinancialSummaryDto` (`ExcessPaymentStatus`, `CollectedExcessAmount`, `OutstandingExcessAmount`, `CollectedAtUtc`) without exposing `OrderPayment.Id`, `OperationId`, `PerformedByUserId`, `PerformedByFullName`, or staff payment `Note`.
- **Fail-Closed Ledger Verification**: `OrderFinancialProjection`, `DailySessionFinancialProjection`, `PaymentQueryService.GetDailySessionCollectionsAsync`, and `PaymentQueryService.GetLedgerHistoryAsync` all evaluate full ledger consistency and fail closed with `409 FINANCIAL_LEDGER_INCONSISTENT` on any structural, revision, temporal, or approval mismatch without performing any writes.
- **`DeliveryFee`**: Session delivery fee remains `null` (`ActualDeliveryFee`/settlement deferred to API-11 completion).

## 7. Implemented Routes

| Controller | Method & Route | Policy | Request / Query | Response |
|---|---|---|---|---|
| `DailySessionsController` | `GET /api/v1/daily-sessions/{id:int}/collections` | `AdminOnly` | `DailySessionCollectionsQueryDto` | `DailySessionCollectionsDto` |
| `OrdersController` | `POST /api/v1/orders/{id:int}/collection` | `AdminOnly` | `CollectOrderExcessRequestDto` | `OrderPaymentOperationResultDto` |
| `OrderPaymentsController` | `POST /api/v1/order-payments/{id:int}/reverse` | `AdminOnly` | `ReverseOrderPaymentRequestDto` | `OrderPaymentOperationResultDto` |
| `OrderPaymentsController` | `GET /api/v1/order-payments` | `AdminOnly` | `OrderPaymentsQueryDto` | `PagedResponseDto<OrderPaymentLedgerItemDto>` |

## 8. Error Matrix

| Error Code | HTTP Status | Trigger |
|---|---|---|
| `VALIDATION_ERROR` | `400` | Invalid DTO parameters, empty `OperationId`, `FromUtc > ToUtc`, >500 chars note/reason, invalid Base64 `RowVersion`. |
| `REVERSAL_REASON_REQUIRED` | `400` | Blank or whitespace-only reversal `Reason`. |
| `AUTH_TOKEN_REVOKED` / `AUTH_FORBIDDEN_ROLE` | `401` / `403` | Revoked admin token mid-transaction or non-Admin caller. |
| `RESOURCE_NOT_FOUND` | `404` | Target `dailySessionId` or `orderId` not found. |
| `PAYMENT_NOT_FOUND` | `404` | Target `paymentId` for reversal does not exist. |
| `ORDER_REVISION_CONFLICT` | `409` | `ExpectedOrderRevision` != current `Order.OrderRevision`. |
| `CONCURRENCY_CONFLICT` | `409` | Stale `OrderRowVersion` on new collection command. |
| `COLLECTION_WINDOW_NOT_ENDED` | `409` | Session is `Open` or current company time is before `ClosingTime`. |
| `INVALID_SESSION_STATE_TRANSITION` | `409` | Collection in `Scheduled`/`Completed`, or reversal in `Scheduled`/`Open`. |
| `ORDER_NOT_CONFIRMED_FOR_COLLECTION` | `409` | Target order is `Draft`, `PendingApproval`, `Rejected`, or `Cancelled`. |
| `ORDER_HAS_NO_EXCESS` | `409` | Confirmed order total is within `DailySession.BasicBudget`. |
| `EXCESS_ALREADY_COLLECTED` | `409` | Active unreversed collection already exists for the order. |
| `PAYMENT_NOT_COLLECTION_TRANSACTION` | `409` | Attempt to reverse a `Reversal` transaction. |
| `PAYMENT_ALREADY_REVERSED` | `409` | Collection transaction already has a compensating reversal. |
| `REVERSAL_BLOCKED_AFTER_COMPLETION` | `409` | Attempt to reverse a payment after `DailySession.Status == Completed`. |
| `OPERATION_ID_CONFLICT` | `409` | Reused `OperationId` with non-matching actor, target, revision, type, or normalized note/reason. |
| `FINANCIAL_LEDGER_INCONSISTENT` | `409` | Corrupted approval/payment ledger invariants detected. |

## 9. Verification & API-11 Handoff

- **Solution Build (`MasnadFood.slnx`)**: `0` warnings, `0` errors.
- **`MasnadFood.ContractTests`**: `32 / 32` passed (`0` failed, `0` skipped).
- **`MasnadFood.ApiTests`**: `106 / 106` passed (`0` failed, `0` skipped), including `20` unit tests in `OrderPaymentLedgerTests` and `5` comprehensive SQL Server HTTP integration test suites in `OrderPaymentsIntegrationTests`.
- **`MasnadFood.DatabaseTests`**: `102 / 102` passed (`0` failed, `0` skipped) against `MasnadFood_Test`.
- **EF Core Migrations**: `0` pending model changes (`MasnadFood.EF`); schema untouched; `MasnadFood_Test` and `MasnadFood_Dev` remain at clean baseline (`Roles=2, Settings=1, Users=0, Sessions=0, Orders=0, Approvals=0, Payments=0`).
- **Next Phase (API-11)**: Restaurant export transitions (`Closed -> Exported`), final `Completed` settlement (`Normal` and `ZeroOrder`) with `DeliveryFee`, and financial summary/reporting endpoints (`SESSION_COMPLETION_BLOCKED_UNPAID_EXCESS` guard on unpaid excess orders).
