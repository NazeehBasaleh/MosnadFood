---
name: mosnad-lunch-rules
description: >
  Domain rules, product flows, and code review checklist for the Mosnad internal lunch-ordering
  app. USE WHEN designing, implementing, or reviewing any feature, API endpoint, EF Core query,
  Blazor component, or copy that touches daily order windows (auto-open and 10:50 AM cutoff),
  employee meal budgets, company-paid delivery fees, or admin self-ordering permissions.
---

# Mosnad Lunch Domain Rules & Review Checklist

Authoritative business rules for **Mosnad (مسند)** employee lunch ordering across `MasnadFood.Core`, `MasnadFood.EF`, `MasnadFood.Api`, and `MosnadFood.Web`.

## Core Business Invariants

1. **Daily Window & 10:50 AM Cutoff:**
   - Lunch ordering opens automatically each workday according to the company schedule and closes strictly at **10:50:00 AM in the configured company timezone** (`CompanyTimeZone`, `Asia/Aden` per `BR-37`).
   - Orders submitted at `10:49:59` (inclusive of `< 10:50:00`) are eligible; orders at or after `10:50:00` **must** be rejected by the server (`409 Conflict` or `422 Unprocessable Entity` via `ProblemDetails`), regardless of client clock or UI state.
   - Always resolve current time through `TimeProvider` (never `DateTime.Now` or `DateTimeOffset.Now` directly) so boundary behavior is deterministic and testable.

2. **Employee Budget, Excess Cash Collection & Company-Paid Delivery Fee (`FIN-01` .. `FIN-16`):**
   - **Superseded Historical Assumption:** Earlier drafts assumed the company paid the entire approved meal cost above the basic budget. That assumption is **explicitly superseded** by `FIN-01` through `FIN-16` while preserving all original historical order, budget, cutoff, and approval records.
   - **Approved Financial Split (`FIN-01`, `FIN-02`, `FIN-08`, `FIN-09`):**
     - `CompanyShare = Min(OrderTotal, BasicBudget)` (paid by the company up to the daily basic budget).
     - `EmployeeShare = Max(0, OrderTotal - BasicBudget)` (paid by the employee **in cash** to the administrator per `FIN-03`; administrators ordering for themselves follow the exact same financial and collection rules per `FIN-09`).
     - `MaximumAllowedTotal = BasicBudget + AllowedBudgetExcess`.
     - **Delivery fee is paid entirely by the company outside the employee's budget (`FIN-08`).** Never add `deliveryFee` into the employee's budget limit check, and never treat unknown (`null`) delivery fees as zero.
     - `RestaurantMealTotal = TotalCompanyFoodShare + TotalEmployeeShare` (`FIN-04`: the administrator pays the full restaurant invoice); `CompanyTotalCost = TotalCompanyFoodShare + DeliveryFee` (when delivery fee is known); `GrandTotal = RestaurantMealTotal + DeliveryFee` (when known).
   - **Excess Cash Collection & Reversal Ledger (`FIN-05` .. `FIN-07`, `FIN-10` .. `FIN-16`):**
     - Only **confirmed orders** (`OrderStatus.Confirmed`) contribute to meal expenses and collectible excess amounts; non-confirmed orders (`Draft`, `PendingApproval`, `Rejected`, `Cancelled`) evaluate to `null` for `ExcessPaymentStatus` (`FIN-16`).
     - Only **administrators** (`Admin` role) record cash collections (`FIN-05`), tracking calculated payment status (`NotRequired`, `Unpaid`, `Paid`), `OccurredAtUtc`, and collecting administrator (`FIN-06`).
     - Collection is permitted **only after** the ordering window has closed and the order is `Confirmed` (`FIN-10`). Partial payments are not supported in V1 (`FIN-07`).
     - A daily session **cannot** become `Completed` while any confirmed order still has an uncollected excess (`FIN-11`).
     - Erroneous collections are corrected via append-only **reversals** (`FIN-12`) in `OrderPayment` (`OrderPayments`, `FIN-15`) with a mandatory non-empty reason (`FIN-14`), mandatory `AuditLog` entry, unique `OperationId` idempotency, and **no reversal allowed after `DailySessionStatus.Completed`** (`FIN-13`).
     - Do **not** introduce employee wallets, online payment gateways, payroll deductions, cash refund workflows, or company-income accounting for employee reimbursements.
   - The UI must display meal subtotal, company share, employee excess (and cash collection status), and delivery fee (`تغطيه الشركة` / company-covered) separately and clearly.

3. **No Proxy Ordering (Admin Self-Order Only):**
   - An Admin (`Admin` role) may manage menus/vendors/daily status and may place **their own personal lunch order**, subject to the same budget and 10:50 AM cutoff rules.
   - **An Admin must NEVER place, edit, or submit a lunch order on behalf of another employee.**
   - Order creation endpoints derive the ordering employee strictly from the authenticated user's JWT claim (`sub` / `NameIdentifier`), never from a request body `EmployeeId` or `TargetUserId`.

4. **Idempotency & Concurrency:**
   - Prevent duplicate orders from double-clicks in Blazor (`isSubmitting` guard) and enforce uniqueness/concurrency on the server/database (e.g., unique constraint per active employee/day where single-order applies, `DbContext` transaction + row-version/atomic budget check).

5. **Approved Administrative & Operational Policies (`AD-06` .. `AD-10`):**
   - **Same-Day Eligibility (`AD-06`):** An employee created or activated while the daily session is open and before `ClosingTime` receives a `DailyParticipant` record through employee administration services and can order that day; activations after cutoff become eligible on the next session. Order services never fabricate participation records.
   - **Zero-Order Session Completion (`AD-07`):** A session with zero confirmed orders and zero unresolved pending approvals may transition directly `Closed -> Completed` with `TotalMealCost = 0` and `DeliveryFee = 0` without a restaurant PDF, fictitious export metadata (`ExportedAtUtc`/`ExportedByUserId = NULL`), or fabricated meal receipt/settlement confirmation (enforced at DB level via `CK_DailySessions_ExportedStatusMetadata` and atomically for child orders in `DailySessionService`). Normal sessions with confirmed orders continue requiring `Closed -> Exported -> Completed`.
   - **Global Logout (`AD-08`):** Logging out rotates `SecurityStamp`, invalidating all access tokens for that account across all devices in V1.
   - **Restaurant Fulfillment Failures (`AD-09`):** Post-export restaurant failures are resolved outside Mosnad Food V1 (no post-export cancellations, refunds, replacement orders, or silent historical overrides).
   - **Combined Final Completion (`AD-10`):** Normal session completion combines meal receipt confirmation, restaurant settlement confirmation, verified full excess collection (`FIN-11`), and actual `DeliveryFee` recording in one action; receipt/settlement flags are inapplicable in zero-order completion mode.

## Required UI & Product States

Every order screen must explicitly specify and handle:
- **قبل الفتح (Pre-open):** Ordering has not opened yet; confirm CTA disabled with clear opening time message.
- **مفتوح (Open):** Countdown/cutoff note (`يُغلق الساعة 10:50 صباحاً`), clear budget vs delivery-fee breakdown, active confirm button (disabled while submitting).
- **أُغلق أثناء المراجعة (Closed during review):** Clear Arabic alert explaining that ordering closed at 10:50 AM, disabling confirmation without losing user-visible context, and offering view-only summary if an order was already confirmed.
- **بعد الإغلاق (Post-close):** Read-only status of today's order (confirmed / not ordered).

## Code Review Checklist (C#, Razor, SQL)

When reviewing changes touching orders, budgets, cutoff, or delivery fees:
- [ ] Time comparisons use `TimeProvider` + explicit company `TimeZoneInfo`, not server local time (`DateTime.Now`).
- [ ] Cutoff check uses `< cutoff` (`10:49:59` allowed, `10:50:00` rejected) consistently in API and UI.
- [ ] Excess above `BasicBudget` (up to `BasicBudget + AllowedBudgetExcess`) is borne by the employee and collected in cash by an administrator only after window close and `OrderStatus.Confirmed` (`FIN-02`, `FIN-03`, `FIN-05`, `FIN-10`).
- [ ] Reversals append a negative-direction `OrderPayment` referencing the original collection with a non-empty reason and `AuditLog`, and are prohibited after `DailySessionStatus.Completed` (`FIN-12`, `FIN-13`, `FIN-14`).
- [ ] Delivery fee is paid solely by the company without reducing employee budgets, and `null` delivery fee is never treated as `0` (`FIN-08`).
- [ ] Order owner comes strictly from authenticated claims; no `EmployeeId` override parameter exists for admins (`FIN-09`).
- [ ] Concurrent submissions, collections, reversals, or session completions participate in shared locking + `OperationId` idempotency.
- [ ] Logs and `ProblemDetails` responses never expose employee PII, salary/budget internals beyond the owner, or secrets.
