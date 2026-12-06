# Mosnad Food — API-09: Approval & Rejection Services Documentation

## 1. Overview

This module implements administrative review (approval and rejection) for employee daily lunch orders exceeding `DailySession.BasicBudget` within `DailySession.BasicBudget + DailySession.AllowedBudgetExcess`.

Total registered production controller routes after API-09: **41** (`Health`: 2, `Auth`: 4, `Employees`: 6, `SystemSettings`: 2, `FoodCategories`: 4, `FoodItems`: 8, `DailySessions`: 3, `Orders`: 8, `Approvals`: 4).

## 2. API-08 Focused Review Corrections Included

1. **Lock Hierarchy Verification**: Confirmed `SystemSettingsService` acquires `MasnadFood:SystemSettings` (rank 2) before `MasnadFood:UserSecurity:{userId}` (rank 3), and all API modules respect the canonical order (`ActiveAdminMembership < SystemSettings < UserSecurity < DailySession < MenuCatalog`).
2. **Strict Cancellation Transitions (`OrdersService.CancelMyTodayAsync`, `OrderQueryService.GetMyTodayAsync`)**: Restricted cancellation strictly to `Draft`, `PendingApproval`, and `Confirmed`; `Rejected` orders cannot be cancelled and must use `POST /api/v1/orders/my-today/revise`.
3. **Complete Revision Audit Payloads (`OrderRevisedAndSubmitted`)**: Logs full `previousItems` and `newItems` arrays (`foodItemId`, `foodItemNameSnapshot`, `unitSnapshot`, `unitPriceSnapshot`, `quantity`, `lineTotal`) alongside statuses, revisions, and totals without altering historical records.
4. **Financial Query Consistency (`OrderQueryService.GetAdminOrdersAsync`)**: When filtering by `ExcessPaymentStatus`, evaluates full `OrderFinancialProjection.Build` (`ApprovalIntegrityEvaluator` + `OrderPaymentLedgerEvaluator`) across matching `Confirmed` candidates before computing `TotalCount` and pagination.
5. **Confirmed Excess Integrity**: Enforced that a `Confirmed` order exceeding `BasicBudget` must hold exactly one matching `Approved` `OrderApproval` record for its active `OrderRevision` (`OrderTotalSnapshot` and `ExcessAmountSnapshot` matching historical totals), otherwise financial projections and queries fail closed (`409 FINANCIAL_LEDGER_INCONSISTENT`).

## 3. Approval & Rejection Lifecycles (`ApprovalsService`)

- **Authorization**: All 4 endpoints on `ApprovalsController` require `SecurityPolicies.AdminOnly`.
- **Approval Eligibility**:
  - Valid active admin (`IsActive`, `MustChangePassword == false`, valid live `"tv"` token fingerprint, `Admin` role) verified inside transaction.
  - `DailySession.Status` is `Open` or `Closed` (`Scheduled`, `Exported`, and `Completed` reject decisions with `409 INVALID_SESSION_STATE_TRANSITION`).
  - Matching `OrderRevision` (`409 ORDER_REVISION_CONFLICT` with `OrderRevisionConflictErrorDetailDto`) and matching `Order.RowVersion` (`409 CONCURRENCY_CONFLICT`).
  - `Order.Status == PendingApproval` (`409 INVALID_ORDER_STATE_TRANSITION` otherwise).
  - Uses strictly historical `OrderItem` snapshots and historical `DailySession.BasicBudget` / `AllowedBudgetExcess` — never revalidates live `FoodItem` prices, availability, or archived state, and never acquires `MenuCatalog` lock.
  - Within-budget (`OrderTotal <= BasicBudget`) orders reject manual approval (`409 INVALID_ORDER_STATE_TRANSITION`). Above-limit orders fail with `422 ORDER_EXCEEDS_MAX_LIMIT`.
- **Approve Behavior (`POST /api/v1/approvals/{orderId:int}/approve`)**:
  - Inserts immutable `OrderApproval` (`Decision = Approved`, historical `OrderTotalSnapshot`, `ExcessAmountSnapshot`, `ReviewedByUserId`, `DecisionAtUtc`, normalized `DecisionNote`).
  - Transitions `Order.Status = Confirmed`, updates `Order.UpdatedAtUtc` (`RowVersion` advances via genuine SQL `UPDATE`), preserves `SubmittedAtUtc` and items, creates **zero** `OrderPayment` records, writes `OrderApproved` audit log, and commits atomically.
- **Reject Behavior (`POST /api/v1/approvals/{orderId:int}/reject`)**:
  - Same revision, RowVersion, session, and budget guards; `DecisionNote` is optional (whitespace-only normalized to `null`, max 500 chars).
  - Inserts immutable `OrderApproval` (`Decision = Rejected`), transitions `Order.Status = Rejected`, advances parent `Order.RowVersion`, preserves items & historical approvals, generates no company meal obligation or employee cash excess obligation, and writes `OrderRejected` audit log.

## 4. Self-Approval, Revisions & Post-Cutoff Behavior

- **Self-Approval**: Calculated dynamically as `IsSelfApproval = ReviewedByUserId == DailyParticipant.UserId` (not stored as a DB column), exposed on pending items, history entries, `OrderApproved`/`OrderRejected` audit events, and held to identical budget and revision limits.
- **Revisions & Historical Decisions**: Material revision before cutoff increments `OrderRevision`, preserves prior `OrderApproval` rows untouched, and requires a new decision if revised total exceeds `BasicBudget`. Prior revision approvals never authorize new revisions. Identical active revisions preserve the current valid approval.
- **Post-Cutoff Resolution**: Administrators may resolve `PendingApproval` orders after employee ordering cutoff (both during stale `Open` sessions past `ClosingTime` and during `Closed` sessions). Resolving the last pending approval leaves the session `Closed` without automatic restaurant export.

## 5. Shared Financial & Approval Integrity (`ApprovalIntegrityEvaluator`)

`ApprovalIntegrityEvaluator` (`MasnadFood.Api/Features/Approvals/ApprovalIntegrityEvaluator.cs`) is reused across `OrderFinancialProjection`, `DailySessionFinancialProjection`, and `OrderQueryService`:
- Verifies no duplicate or future-revision approvals exist.
- Ensures non-confirmed orders carry zero `OrderPayment` rows and `PendingApproval`/`Draft` orders carry zero current-revision decisions.
- Ensures automatically confirmed within-budget orders carry no artificial current-revision approvals.
- Ensures `Confirmed` excess orders have exactly 1 `Approved` decision on the active `OrderRevision` with exact `OrderTotalSnapshot` and `ExcessAmountSnapshot` matches within `MaximumAllowedTotal`.

## 6. Transaction & Lock Ordering Protocol

Approvals strictly acquire transaction-scoped SQL Server `sp_getapplock` locks in canonical hierarchical order:
1. `MasnadFood:UserSecurity:{actorAdminId:D}` (`Shared`)
2. `MasnadFood:DailySession:{businessDate:yyyy-MM-dd}` (`Exclusive`)

Database uniqueness (`UX_OrderApprovals_OrderId_OrderRevision`) and EF Core `RowVersion` concurrency provide the final atomic barrier against duplicate decisions.

## 7. Implemented Routes (`ApprovalsController`)

Base route: `/api/v1/approvals` (All `[Authorize(Policy = SecurityPolicies.AdminOnly)]`)

| Method & Route | Query / Request | Response | Description |
|---|---|---|---|
| `GET /api/v1/approvals/pending` | `PendingApprovalsQueryDto` | `PagedResponseDto<PendingApprovalOrderDto>` | Lists `PendingApproval` orders (including closed sessions) with historical snapshots and `IsSelfApproval`. |
| `POST /api/v1/approvals/{orderId:int}/approve` | `OrderApprovalDecisionRequestDto` | `OrderDetailDto` | Approves pending excess order revision and creates collectible employee excess obligation (`Unpaid`). |
| `POST /api/v1/approvals/{orderId:int}/reject` | `OrderApprovalDecisionRequestDto` | `OrderDetailDto` | Rejects pending excess order revision without creating financial obligations. |
| `GET /api/v1/approvals/history` | `ApprovalHistoryQueryDto` | `PagedResponseDto<OrderApprovalHistoryDto>` | Lists immutable historical approval/rejection decisions with `IsSelfApproval` and decision filters. |

## 8. Error Matrix

| Error Code | HTTP Status | Trigger |
|---|---|---|
| `VALIDATION_ERROR` | `400` | Invalid DTO fields, invalid `OrderRevision`, oversized note (>500), invalid Base64 `RowVersion`. |
| `AUTH_TOKEN_REVOKED` | `401` | Expired/revoked admin JWT or stale `"tv"` fingerprint mid-transaction. |
| `AUTH_ACCOUNT_DISABLED` / `AUTH_PASSWORD_CHANGE_REQUIRED` / `AUTH_FORBIDDEN_ROLE` | `403` | Inactive admin, uncompleted temporary password change, or non-Admin caller. |
| `RESOURCE_NOT_FOUND` | `404` | Target `orderId` does not exist. |
| `ORDER_REVISION_CONFLICT` | `409` | Request `OrderRevision` does not match current `Order.OrderRevision` (`OrderRevisionConflictErrorDetailDto`). |
| `CONCURRENCY_CONFLICT` | `409` | Stale `RowVersion`, concurrent write race, or duplicate decision constraint collision. |
| `INVALID_ORDER_STATE_TRANSITION` | `409` | Order is not `PendingApproval` or is within `BasicBudget`. |
| `INVALID_SESSION_STATE_TRANSITION` | `409` | `DailySession.Status` is `Scheduled`, `Exported`, or `Completed`. |
| `FINANCIAL_LEDGER_INCONSISTENT` | `409` | Incompatible payments or broken approval snapshot invariants detected. |
| `ORDER_EMPTY_ITEMS` / `ORDER_EXCEEDS_MAX_LIMIT` | `422` | Empty order items or order exceeding historical `BasicBudget + AllowedBudgetExcess`. |

## 9. Verification & Future API Phases

- Solution Build (`MasnadFood.slnx`): `0` warnings, `0` errors.
- `MasnadFood.ContractTests`: `32 / 32` passed.
- `MasnadFood.ApiTests`: `79 / 79` passed (`ApprovalIntegrityTests`, `ApprovalsIntegrationTests`, and all prior unit & integration tests).
- `MasnadFood.DatabaseTests`: `102 / 102` passed on `MasnadFood_Test`.
- **Deferred to API-10**: Administrative cash excess collection and append-only collection reversals (`OrderPayments`, `OperationId` idempotency, `CanCollect` enforcement only after window close and `Confirmed` + valid excess approval).
- **Deferred to API-11**: Restaurant PDF export (`Closed -> Exported`), final normal/zero-order session completion (`Closed/Exported -> Completed`), and financial reporting endpoints.
