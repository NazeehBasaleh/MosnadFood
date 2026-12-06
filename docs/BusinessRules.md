# Mosnad Food — Authoritative Business Rules Reference

> **Source Limitation Notice:** The original external numbered `BR-01` through `BR-64` specification document is not stored in this repository. Only the verified identifiers cited directly in approved architectural sessions (`BR-37`, `BR-53`) and the verified rules in [CLAUDE.md](../CLAUDE.md), [.claude/skills/mosnad-lunch-rules/SKILL.md](../.claude/skills/mosnad-lunch-rules/SKILL.md), and the EF Core / SQL Server schema are recorded here without fabricating missing historical numbering or wording.

## 1. Timezone, Daily Ordering Window, and Cutoff Rules

- **`BR-37` (Approved Timezone):** Business dates, opening/closing cutoffs, and session boundaries use **`Asia/Aden`** (`SystemDefaults.TimeZoneId`) via injected `TimeProvider` (never server-local `DateTime.Now`).
- **Default Cutoff:** `10:50:00` in `Asia/Aden` (`SystemDefaults.DefaultClosingTime`). Orders submitted strictly before `ClosingTime` (`< ClosingTime`) are valid; requests at or after `ClosingTime` must be rejected by the server.
- **Automatic Session Lifecycle:** Daily sessions open and close automatically via background scheduling; manual open/close endpoints are prohibited. Every order mutation independently verifies the authoritative window without trusting scheduler timing or client clocks.
- **Same-Day Eligibility (`AD-06`):** `DailyParticipant` records are created when the daily session opens and also by employee administration services when creating or activating an employee during an active open ordering window before `ClosingTime`. Order services must never fabricate participation automatically or retroactively reconstruct participation after a missed window.

## 2. Historical Snapshot Isolation & Data Integrity

- **Immutable Snapshots:** `DailySession` captures `BasicBudget`, `AllowedBudgetExcess`, `OpeningTime`, `ClosingTime`, and `RestaurantName` snapshots without FK coupling to `SystemSetting` (`Id = 1`). Note: `DailySession` does not store a historical `RestaurantPhone` snapshot.
- **Menu Snapshots & Approvals:** `OrderItem` stores `FoodItemNameSnapshot`, `UnitSnapshot`, and `UnitPriceSnapshot`. Pending approvals use submitted price snapshots and are not invalidated by subsequent menu price/availability changes.
- **Audit & Financial Ledger Protection:** `OrderApproval`, `AuditLog`, and `OrderPayment` are append-only (`SaveChanges` interceptor + non-cascading `NO ACTION` foreign keys). Physical deletion of `ApplicationUser`, `Order`, `FoodItem`, `FoodCategory`, or historical financial rows is prohibited.
- **`BR-53` (Restaurant Export Gate):** Exporting a session (`Closed -> Exported`) requires zero unresolved `PendingApproval` orders. Uncollected employee excess does not block restaurant export.

## 3. Superseded Financial Assumptions

- **Superseded Rule:** Earlier architecture drafts assumed the company paid the entire approved meal cost above the basic daily budget.
- **Replacement:** Explicitly superseded by **`FIN-01` through `FIN-16`**. Employees bear the approved excess in cash paid to the administrator, while the company pays only up to `BasicBudget` per confirmed order plus `DeliveryFee` separately.

## 4. Approved Financial Rules (`FIN-01` .. `FIN-16`)

| ID | Approved Rule |
| :--- | :--- |
| `FIN-01` | The company pays up to the basic daily budget (`BasicBudget`) per confirmed order. |
| `FIN-02` | The employee pays the approved excess amount (`Max(0, OrderTotal - BasicBudget)`). |
| `FIN-03` | The employee pays the excess amount in cash to the administrator. |
| `FIN-04` | The administrator pays the total restaurant invoice (`TotalCompanyFoodShare + TotalEmployeeShare`). |
| `FIN-05` | Only administrators record cash collections (`Admin` role). |
| `FIN-06` | Track payment status, collection UTC timestamp, and collecting administrator identity. |
| `FIN-07` | Partial payments are not supported in V1; full approved excess must be collected in one transaction. |
| `FIN-08` | The company pays the entire delivery fee separately outside employee budgets (`null` is never treated as `0`). |
| `FIN-09` | Administrators ordering meals follow the exact same financial, budget, approval, and excess-collection rules as employees. |
| `FIN-10` | Cash collection is permitted only after the ordering window has closed and the order is `Confirmed`. |
| `FIN-11` | A daily session cannot become `Completed` while any confirmed order has an outstanding excess balance. |
| `FIN-12` | Incorrectly recorded collections can be reversed via a compensating transaction with mandatory audit history. |
| `FIN-13` | Payment reversal is prohibited after `DailySession.Status` becomes `Completed`. |
| `FIN-14` | A non-empty reversal reason (`<= 500` chars) is mandatory for every reversal transaction. |
| `FIN-15` | The ledger entity name is `OrderPayment` and the SQL Server table name is `OrderPayments`. |
| `FIN-16` | Calculated `ExcessPaymentStatus` is `null` for non-confirmed orders (`Draft`, `PendingApproval`, `Rejected`, `Cancelled`). |

## 5. Approved Administrative & Product Decisions (`AD-01` .. `AD-10`)

| ID | Approved Decision |
| :--- | :--- |
| `AD-01` | Administrators may manage other administrator accounts while protecting the last active administrator. |
| `AD-02` | Approval rejection notes (`DecisionNote`) are optional with a maximum length of 500 characters. |
| `AD-03` | Delivery fees cannot be modified after `DailySession.Status` reaches `Completed` in V1. |
| `AD-04` | Employees can directly revise submitted orders (or resubmit rejected/cancelled orders) before cutoff via atomic revise-and-submit, preserving `Order.Id` and incrementing `OrderRevision`. |
| `AD-05` | General food item updates, price changes, availability toggles, and archiving remain separate administrative operations. |
| `AD-06` | Same-day employee eligibility: employees created/activated after session opening and before cutoff receive `DailyParticipant` eligibility during account provisioning/activation; post-cutoff activations become eligible on the next session. |
| `AD-07` | Zero-order session completion: a session with `0` confirmed orders and `0` pending approvals may transition directly `Closed -> Completed` with `TotalMealCost = 0`, `DeliveryFee = 0`, no restaurant PDF, no fictitious export metadata (`ExportedAtUtc = NULL`, `ExportedByUserId = NULL`), and no fabricated meal receipt or settlement confirmation. Normal sessions with confirmed orders continue requiring `Closed -> Exported -> Completed`. Applied via corrective migration `20261205221326_AllowZeroOrderSessionCompletion` updating `CK_DailySessions_ExportedStatusMetadata`; `DailySessionService` must still atomically verify `ConfirmedOrdersCount == 0` and `PendingApprovalOrdersCount == 0` under the shared `DailySession` lock because a SQL row-level CHECK constraint cannot inspect child `Orders` rows. |
| `AD-08` | Global logout: `POST /api/v1/auth/logout` rotates `SecurityStamp`, invalidating all active JWT tokens for that account across all devices in V1. |
| `AD-09` | Restaurant fulfillment failures after export are handled outside Mosnad Food V1 (no post-export cancellation, refund, replacement order workflows, or silent historical edits). |
| `AD-10` | Combined final completion: normal completion requires explicit confirmation of meal receipt (`ReceiptConfirmed`), restaurant settlement (`RestaurantSettlementConfirmed`), collected excess (`FIN-11`), and `DeliveryFee`; these restaurant confirmations are not applicable for zero-order completion (`AD-07`). |

## 6. Authorization & Security Invariants

- All order mutations derive the employee exclusively from validated JWT `sub` / `NameIdentifier` claims; proxy ordering by administrators is forbidden.
- No public self-registration and no HTTP bootstrap endpoint exist; initial admin creation is CLI-only.
- Every protected request checks live database state (`IsActive`, `MustChangePassword`, and derived `SecurityStamp` fingerprint without exposing raw `SecurityStamp`).
- Cash collected from employees is reimbursement/pass-through cash for restaurant settlement and must never be accounted as company income.
