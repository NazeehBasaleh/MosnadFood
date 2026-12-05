---
name: mosnad-testing
description: >
  Testing strategy and acceptance verification for Mosnad across MasnadFood.Core,
  MasnadFood.EF, MasnadFood.Api, and MosnadFood.Web. USE WHEN writing or reviewing
  unit tests, WebApplicationFactory API integration tests, EF Core concurrency tests,
  deterministic TimeProvider cutoff tests (10:49:59 vs 10:50:00), or Blazor component tests.
---

# Mosnad Testing & QA

Automated testing and acceptance verification guidelines for the **Mosnad** solution.

## Essential Acceptance Scenarios

Every lunch-ordering test suite should cover:
1. **Deterministic Cutoff Boundary (`TimeProvider`):**
   - Inject `TimeProvider` (e.g., `FakeTimeProvider` in tests) converted to the configured company timezone.
   - Verify `10:49:59` succeeds (`200`/`201`) and `10:50:00` is rejected (`409`/`422` `ProblemDetails`) **without** depending on the test runner's system clock or local timezone.
   - Also test pre-open time (before daily opening) is rejected.
2. **Admin Self-Order vs. Forbidden Proxy Order:**
   - Admin authenticated with their own JWT can place an order for themselves within their budget before `10:50:00`.
   - Any attempt by an Admin (or Employee) to submit an order specifying another employee's ID (via payload/route/claim mismatch) is rejected (`403 Forbidden` or ignored/prevented by server-derived identity, with explicit test assertion that no order is created for the other employee).
3. **Delivery Fee Outside Employee Budget:**
   - Example: Employee remaining budget = `30`, meal total = `30`, delivery fee = `10` -> order succeeds, employee remaining budget becomes `0` (not `-10`), and company delivery fee is recorded separately.
   - Meal total = `31` with budget `30` -> rejected regardless of delivery fee.
4. **Concurrency & Double-Submit Protection:**
   - Simultaneous order requests from the same employee (or double-click in UI) do not exceed budget or create duplicate orders.
5. **Blazor Interactive Server Component & Flow Tests:**
   - Confirm button states before open, open, submitting (disabled during request to prevent double-click), and closed-during-review (`10:50` reached while reviewing).
   - Prerendering / disconnected circuit resilience where applicable.

## Core Testing Rules

- **Never use `DateTime.Now` in testable domain logic** — always inject `TimeProvider`.
- **Never touch production SQL Server** — use isolated LocalDB / container / SQLite or `WebApplicationFactory` test fixtures clearly separated from production config.
- **Verify real builds and tests:** Run `dotnet build` and `dotnet test` after changes and report exact pass/fail counts without guessing.
