# Mosnad Food — API-12: Financial Reports & Audit Logs

## 1. Overview & Module Scope

API-12 delivers the administrative financial reporting and immutable audit log query capabilities for **Masnad Food**, increasing the verified production API surface from **49** to **53** endpoints without schema modifications, EF migrations, or duplicate financial calculations.

All four new endpoints are read-only, strictly protected by `[Authorize(Policy = SecurityPolicies.AdminOnly)]` (`Admin` role, active account, password change completed), and aligned cleanly with existing `MasnadFood.Core.Contracts.Reports` and `MasnadFood.Core.Contracts.AuditLogs` contracts.

---

## 2. Implemented Production Endpoints (+4 Endpoints, Total = 53)

### 2.1 Financial Reports (`/api/v1/reports`) — `ReportsController`

| Method | Route | Policy | Response Contract | Purpose |
| :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/reports/daily-financial?businessDate=yyyy-MM-dd` | `AdminOnly` | `DailyFinancialReportDto` | Authoritative single-day financial reconciliation, confirmed order lines, pending projections, self-approvals, and completeness state. |
| `GET` | `/api/v1/reports/period-financial?fromDate=yyyy-MM-dd&toDate=yyyy-MM-dd` | `AdminOnly` | `PeriodFinancialReportDto` | Aggregated period totals (daily, weekly, monthly, or custom range up to `366` days) with calendar-day `DailyBreakdown`. |
| `GET` | `/api/v1/reports/employee-participation` | `AdminOnly` | `PagedResponseDto<EmployeeParticipationReportItemDto>` | Paginated historical employee participation and financial summary derived from `DailyParticipants` and `Orders`. |

### 2.2 Audit Logs (`/api/v1/audit-logs`) — `AuditLogsController`

| Method | Route | Policy | Response Contract | Purpose |
| :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/audit-logs` | `AdminOnly` | `PagedResponseDto<AuditLogDto>` | Indexed filtering over immutable `AuditLogs` (`FromUtc`, `ToUtc`, `ActorUserId`, `ActorType`, `Action`, `EntityType`, `EntityId`) with deterministic `OccurredAtUtc DESC, Id DESC` ordering and defensive read-side secret scrubbing. |

---

## 3. Financial Reconciliation, Integrity & Completeness Rules

### 3.1 Single Source of Financial Truth

`MasnadFood.Api.Features.Reports.ReportFinancialProjection` reuses the existing domain evaluators cleanly with zero duplicated calculation paths:

- `BudgetCalculator.CalculateShares(orderTotal, session.BasicBudget)` for company vs employee shares using the session's immutable `BasicBudget` and `AllowedBudgetExcess` snapshots.
- `ApprovalIntegrityEvaluator.Evaluate(...)` ensuring every confirmed over-budget order holds a revision-matched `Approved` record with matching `OrderTotalSnapshot` and `ExcessAmountSnapshot`.
- `OrderPaymentLedgerEvaluator.Evaluate(...)` ensuring append-only `OrderPayments` collections, compensating reversals, and recollections reconcile to exact employee excess obligations.

If any order or session exhibits corrupted approval/payment state or completed-session invariant violations, reporting fails closed with `409 Conflict` (`ApiErrorCodes.FinancialLedgerInconsistent`) rather than surfacing partial or misleading totals.

### 3.2 Snapshot Preservation & Order Status Classification

- All confirmed line and session totals read exclusively from historical `OrderItem` snapshots (`UnitPriceSnapshot`, `FoodItemNameSnapshot`) and `DailySession` snapshots (`BasicBudget`, `AllowedBudgetExcess`, `RestaurantName`). Subsequent edits to menu items, prices, system settings, or employee deactivation never mutate historical reports.
- `Draft`, `Rejected`, and `Cancelled` orders never contribute to financial totals (`TotalMealCost`, `TotalCompanyFoodShare`, `TotalEmployeeExcess`).
- `PendingApproval` orders never pollute confirmed totals; they are reported separately in `DailyFinancialReportDto.ProjectedPendingMealCost` and `ProjectedPendingExcess`.
- Self-approved excess orders (`OrderApproval.Decision == Approved` and `OrderApproval.ReviewedByUserId == employeeUserId`) are flagged (`IsSelfApproved`) and summarized in `SelfApprovedOrdersCount` and `SelfApprovedExcessTotal`.

### 3.3 Period Aggregation & Deduplication Rules

- **Bounded Range Protection:** Both period financial and employee participation queries validate `FromDate <= ToDate` and `span <= 366` days (`ReportsService.MaxReportRangeDays`). Requests exceeding `366` days fail cleanly with `400 VALIDATION_ERROR`.
- **Distinct Debtor Count:** `PeriodFinancialReportDto.EmployeesWithOutstandingExcessCount` counts distinct `EmployeeUserId` values across the period rather than summing per-day counts.
- **Delivery Fee Accounting:** `DeliveryFee` is aggregated strictly once per session (`KnownDeliveryFees`). Missing calendar dates (`MissingSession`) never increment `SessionsWithUnknownDeliveryFeeCount`. Whenever `SessionsCount == 0` or `SessionsWithUnknownDeliveryFeeCount > 0`, `CompanyTotalCost` and `GrandTotal` remain `null` instead of understating unsettled costs.
- **Historical Participation Preservation:** `EmployeeParticipationReportItemDto` anchors eligibility in persisted `DailyParticipant` rows, preserving deactivated (`IsActive == false`) and admin accounts that participated in historical sessions. Optional `UserId` and `HasOutstandingExcessOnly` filters and ordinal-deterministic sorting run before pagination.
- **Cancelled Never-Submitted Drafts Excluded:** `EmployeeParticipationReportItemDto.CancelledOrdersCount` counts only `OrderStatus.Cancelled` records that were previously submitted (`SubmittedAtUtc != null`), excluding abandoned unsubmitted drafts.
- **Future vs Missed Dates Limitation:** Because `FinancialCompletenessStatus` preserves existing `MasnadFood.Core` contract values (`MissingSession = 8`), dates without a session — whether past missed operational days or future calendar dates — share `MissingSession`. UI/API consumers must distinguish future dates by comparing `BusinessDate` against the authoritative company business date (`GET /api/v1/daily-sessions/current`). When a period mixes completed sessions with missing dates, `CompanyTotalCost`/`GrandTotal` sum the recorded `SessionsCount` scope cleanly while `MissingSessionsCount` and `DailyBreakdown` highlight days with no session rather than presenting them as confirmed zero-cost operating days.

### 3.4 `FinancialCompletenessStatus` Precedence

Single-day completeness evaluates strictly in precedence order:
1. `MissingSession` (`8`) — no persisted `DailySession` for `BusinessDate`.
2. `SessionNotClosed` (`6`) — session status is `Scheduled` or `Open`.
3. For `Completed`: `ZeroOrderCompleted` (`7`) when `ConfirmedOrdersCount == 0`, otherwise `Complete` (`1`).
4. For `Closed` / `Exported`:
   - `PendingApprovals` (`2`) if `PendingApprovalOrdersCount > 0`.
   - `AwaitingCollectionAndDelivery` (`5`) if unpaid excess > 0 and `DeliveryFee == null`.
   - `AwaitingExcessCollection` (`3`) if unpaid excess > 0 and `DeliveryFee != null`.
   - `AwaitingDeliveryFee` (`4`) if unpaid excess == 0 and `DeliveryFee == null`.
   - `Complete` (`1`) otherwise.

Period completeness follows the same conservative hierarchy: `MissingSession` (when `SessionsCount == 0`) -> `SessionNotClosed` -> `PendingApprovals` -> `AwaitingCollectionAndDelivery` -> `AwaitingExcessCollection` -> `AwaitingDeliveryFee` -> `ZeroOrderCompleted` (when all existing sessions are zero-order completed) -> `Complete`.

---

## 4. Transactional Consistency Without Database-Wide Snapshot Settings

To eliminate torn cross-table reads during concurrent order approvals, excess collections, reversals, recollections, exports, or session completions **without altering SQL Server database-level `ALLOW_SNAPSHOT_ISOLATION` settings**:

- `GetDailyFinancialReportAsync` opens a short `IsolationLevel.ReadCommitted` transaction on SQL Server and acquires a transaction-scoped **Shared** application lock on `AppLockResources.DailySession(businessDate)`.
- `GetPeriodFinancialReportAsync` and `GetEmployeeParticipationReportAsync` acquire batched transaction-scoped **Shared** application locks (`AppLockHelper.AcquireSharedTransactionLocksAsync`) strictly for **mutable / non-`Completed` sessions** (`Status != DailySessionStatus.Completed`) in chronological ascending order. Finalized `Completed` historical sessions are immutable under `FIN-13`/`AD-03`/`AD-09` and skip lock round-trips, eliminating unnecessary `366`-day contention against active session scheduling and ordering without relaxing `IsolationLevel.ReadCommitted` snapshot consistency.

For measured `366`-day SQL Server lock contention benchmarks (`706 ms` cold full range, `245–248 ms` concurrent order/scheduler overlap), see [BackgroundJobs.md](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/docs/BackgroundJobs.md#L97-L110).

---

## 5. Audit Log Query & Privacy Safeguards

- `AuditLogQueryService` executes parameterized `AsNoTracking()` EF Core queries directly against existing `AuditLogs` indexes (`IX_AuditLogs_OccurredAtUtc`, `IX_AuditLogs_ActorUserId_OccurredAtUtc`, `IX_AuditLogs_EntityType_EntityId_OccurredAtUtc`).
- Pagination executes `CountAsync` followed by `.OrderByDescending(l => l.OccurredAtUtc).ThenByDescending(l => l.Id).Skip(...).Take(...)`.
- `ActorUser` left-joins cleanly so `AuditActorType.System` events return `ActorUserId = null` and `ActorFullName = null`.
- `AuditJsonSanitizer.Sanitize(...)` parses `OldValuesJson` and `NewValuesJson` on read, normalizes property names across case, underscores, and hyphens (`api_key`, `access-token`, `signing_key`, `password_hash`, `security_stamp`, `client_secret`, etc.), recursively scrubs nested objects/arrays, fails closed to `"[UNPARSEABLE_AUDIT_PAYLOAD]"` on invalid/unexpected non-JSON historical strings, and scrubs common embedded patterns (`Bearer <jwt>`, `Password=...;`) without altering database rows or redacting legitimate hashes (`exportContentHash`). Arbitrary free-text secret detection cannot be exhaustively guaranteed by field-name/regex filtering alone; explicit allowlisted anonymous projection in `AuditWriter` remains the primary security control.

---

## 6. API-11.1 Visual Review Handover Refinements & Arabic PDF Text-Extraction Note

Preserving the approved core PDF stack (`SkiaSharp` + `Topten.RichTextKit` + embedded `Readex Pro` + Mosnad design tokens/assets), the following narrow refinements were completed:

1. **Removed Redundant Page-1 Header Repetition (`BrandedHeader.cs`):** Removed the duplicated `documentReference` + `businessDate` stack from the top-left of Page 1 (`DocumentInformation` remains the authoritative reference/date card and `BrandedFooter` retains pagination sheet traceability), replacing top-left header space with a subtle `"نظام وجبات الغداء المؤسسي"` masthead caption.
2. **Medium Weight for Item Names (`RestaurantOrderPdfRenderer.cs`):** Lowered ordinary `الصنف` cells from `WeightSemiBold` (`600`) to `WeightMedium` (`500`) so bold hierarchy stays cleanly anchored on headings, headers, quantities, line totals, and the financial summary box.
3. **Increased Table-to-Footer Separation (`PdfLayoutTokens.cs`, `BrandedFooter.cs`):** Increased `MarginBottom` from `42pt` (`56px * 0.75`) to `51pt` (`68px * 0.75`) while anchoring `FooterDividerBottomOffset = 36f`, ensuring at least `15pt` of clean vertical whitespace between the last table/summary element and the footer rule on every page.
4. **Explicit Currency on Monetary Columns & BiDi Punctuation Isolation (`RestaurantOrderPdfRenderer.cs`):** Rebalanced RTL column widths cleanly (`30 + 179.28 + 70 + 54 + 92 + 98 = 523.28pt`) so monetary headers read `"سعر الوحدة (ر.ي)"` and `"الإجمالي (ر.ي)"` without wrapping/clipping, and added First-Strong Isolate (`U+2068`/`U+2069`) wrapping around mixed parenthesized item/unit substrings via `IsolateMixedArabicPunctuation`.
5. **Documented Limitation — Arabic `/ToUnicode` Text Extraction:** Under `Topten.RichTextKit` + `SkiaSharp` (`SKDocument.CreatePdf`), HarfBuzz shapes Arabic text directly to glyph IDs before submitting glyph-ID runs to Skia's PDF backend. Because Skia's PDF backend emits shaped glyph-ID runs without original UTF-8 cluster `/ToUnicode` mappings for non-ASCII shaped Arabic glyphs, visual rendering and print fidelity are exact with embedded `Readex Pro`, while programmatic PDF copy/search extracts Latin/ASCII/numeric spans reliably and only partial Arabic Unicode clusters. Resolving full Arabic `/ToUnicode` extraction would require replacing or bypassing glyph-ID-only `RichTextKit` draw paths and remains intentionally out of scope per the approved API-11.1 PDF engine decision.
