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
   - Lunch ordering opens automatically each workday according to the company schedule and closes strictly at **10:50:00 AM in the configured company timezone** (`CompanyTimeZone`, e.g. `Asia/Riyadh`).
   - Orders submitted at `10:49:59` (inclusive of `< 10:50:00`) are eligible; orders at or after `10:50:00` **must** be rejected by the server (`409 Conflict` or `422 Unprocessable Entity` via `ProblemDetails`), regardless of client clock or UI state.
   - Always resolve current time through `TimeProvider` (never `DateTime.Now` or `DateTimeOffset.Now` directly) so boundary behavior is deterministic and testable.

2. **Employee Budget & Company-Paid Delivery Fee:**
   - Every eligible employee has a meal budget (daily or per-period as configured).
   - **Delivery fee is paid by the company outside the employee's budget.**
   - Budget validation checks `mealItemsTotal <= employeeAvailableBudget` — **never** add `deliveryFee` into the employee's budget deduction or budget limit check.
   - The UI must display meal subtotal, employee remaining budget, and delivery fee (`تغطيه الشركة` / company-covered) separately and clearly so employees are never misled into thinking delivery reduces their allowance.

3. **No Proxy Ordering (Admin Self-Order Only):**
   - An Admin (`Admin` role) may manage menus/vendors/daily status and may place **their own personal lunch order**, subject to the same budget and 10:50 AM cutoff rules.
   - **An Admin must NEVER place, edit, or submit a lunch order on behalf of another employee.**
   - Order creation endpoints derive the ordering employee strictly from the authenticated user's JWT claim (`sub` / `NameIdentifier`), never from a request body `EmployeeId` or `TargetUserId`.

4. **Idempotency & Concurrency:**
   - Prevent duplicate orders from double-clicks in Blazor (`isSubmitting` guard) and enforce uniqueness/concurrency on the server/database (e.g., unique constraint per active employee/day where single-order applies, `DbContext` transaction + row-version/atomic budget check).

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
- [ ] Delivery fee is stored/tracked on the order or daily batch without reducing the employee's meal budget.
- [ ] Order owner comes strictly from authenticated claims; no `EmployeeId` override parameter exists for admins.
- [ ] Concurrent submissions or simultaneous requests cannot exceed budget or create duplicate orders.
- [ ] Logs and `ProblemDetails` responses never expose employee PII, salary/budget internals beyond the owner, or secrets.
