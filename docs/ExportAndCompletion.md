# Mosnad Food — API-11: Restaurant PDF Export & Daily Session Completion Documentation

## 1. Overview

This module implements restaurant order export previews, Arabic RTL A4 PDF generation, two-phase transactionally safe restaurant exports, reproducible historical PDF downloads, normal meal settlement completion (`AD-10`, `FIN-11`), and zero-order completion (`AD-07`).

Total registered production controller routes after API-11: **49** (`Health`: 2, `Auth`: 4, `Employees`: 6, `SystemSettings`: 2, `FoodCategories`: 4, `FoodItems`: 8, `DailySessions`: 8, `Orders`: 9, `Approvals`: 4, `OrderPayments`: 2).

## 2. API-10 Focused Review Verification

All API-10 invariants remain verified and covered:
- `CanCollect` enforces both `DailySessionStatus.Closed | Exported` and `orderingWindowEnded == true`.
- `CanReverse` transitions to `false` once `DailySessionStatus.Completed` is reached.
- `OperationId` idempotency preserves exact original transaction payloads alongside live financial projections.
- Historical collections and reversals remain append-only (`AppendOnlySaveChangesInterceptor` + `NO ACTION` FKs).
- `ApprovalIntegrityEvaluator` and `OrderPaymentLedgerEvaluator` run on all financial read and write paths and fail closed (`409 FINANCIAL_LEDGER_INCONSISTENT`) on ledger corruption.
- Session-wide financial totals in `PaymentQueryService.GetDailySessionCollectionsAsync` remain invariant across status filters and pagination.
- `SqlServerAuthTestHelper` preserves seeded `Roles` (`2`) and `SystemSettings` (`Id = 1`).

## 3. Restaurant Order Aggregation (`RestaurantOrderAggregator`)

Implemented in `MasnadFood.Api/Features/DailySessions/RestaurantOrderAggregator.cs`:
- Aggregates strictly `OrderStatus.Confirmed` order items; `Draft`, `PendingApproval`, `Rejected`, and `Cancelled` orders are excluded.
- Groups by complete historical snapshot tuple `(FoodItemId, FoodItemNameSnapshot, UnitSnapshot, UnitPriceSnapshot)` using exact ordinal matching so price changes, name edits, or unit variations never merge improperly.
- Computes `TotalQuantity` as `long` using `checked` addition and `LineTotal = checked(UnitPriceSnapshot * TotalQuantity)`, verifying `Sum(LineTotals) == TotalMealCost` and `decimal(18,2)` limits without silent rounding.
- Computes a canonical SHA-256 export fingerprint over `(DailySessionId, BusinessDate, RestaurantName, ConfirmedOrderIds/Revisions/ApprovedApprovalIds, AggregatedItems, TotalMealCost)` excluding volatile `OrderPayments` changes.

## 4. PDF Library Evaluation & Font Licensing Decision

- **Licensing Evaluation**: Inspected cached `QuestPDF 2026.9.1 LICENSE.md`, which restricts free Community usage to entities with consolidated annual gross revenue under USD 1,000,000. Because corporate eligibility evidence is outside repository scope, QuestPDF was not adopted blindly.
- **Selected Engine (Commercial-Unrestricted Permissive Stack)**:
  - `SkiaSharp` (`4.159.0`, **MIT**) + `SkiaSharp.HarfBuzz` (`4.159.0`, **MIT**) for vector A4 PDF generation (`SKDocument.CreatePdf`).
  - `Topten.RichTextKit` (`0.7.177`, **Apache-2.0**) for UAX #9 Unicode BiDi, line wrapping, and HarfBuzz RTL glyph shaping.
  - Test verification tooling only (`MasnadFood.ApiTests`): `PdfPig` (`0.1.16`, **Apache-2.0**) and `PDFtoImage` (`5.4.0`, **MIT**).
- **Arabic Typography & Redistribution**:
  - Uses **Readex Pro** (`ReadexPro-Regular.ttf`, `ReadexPro-SemiBold.ttf`, `ReadexPro-Bold.ttf`) from `github.com/ThomasJockin/readexpro`, embedded directly in `MasnadFood.Api` (`Infrastructure/Documents/Fonts/`) under **SIL Open Font License 1.1 (`OFL.txt`)** via `EmbeddedArabicFontProvider` (zero dependency on developer Windows fonts).

## 5. PDF Rendering Architecture (`RestaurantOrderPdfRenderer` & PDF Design System)

- Stateless `Singleton` with zero `DbContext` or `HttpContext` coupling, accepting immutable `RestaurantOrderPdfModel` and configurable `RestaurantOrderPdfOptions` (`MaxItemsCount = 5000`, `MaxPages = 100`, `MaxPdfBytes = 10 MB`).
- Composes the reusable **API-11.1 Corporate PDF Design System** (`Infrastructure/Documents/DesignSystem/` & `Infrastructure/Documents/Components/`) implementing tokens derived directly from `MosnadFood.Web/wwwroot/css/design-system/` (`0.75 pt/px` conversion) and genuine `mosnad.net` logo assets:
  - `BrandedHeader`, `DocumentInformation`, `PdfDataTable`, `FinancialSummary`, and `BrandedFooter`.
  - Arabic corporate title **«طلب تجهيز وجبات الغداء»**, 6-column A4 RTL table (`م` | `الصنف` | `الوحدة` | `الكمية` | `سعر الوحدة` | `الإجمالي`) with clutter-free exact decimal formatting, repeated table headers across pages, **«إجمالي قيمة الوجبات»** in `ريال يمني`, footer (`mosnad.net`, reference, `صفحة X من Y`), and strict exclusion of employee PII, budgets, excess obligations, `OperationId`s, or unstored historical restaurant phone numbers. See [PdfDesignSystem.md](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/docs/PdfDesignSystem.md).

## 6. Two-Phase Transactionally Safe Export & Historical Download

- **`GET /api/v1/daily-sessions/{id:int}/export/preview`**: Read-only (`AsNoTracking`), returns aggregated currently confirmed items, `PendingApprovalsCount`, `CanExport`, and `ExportBlockedReason` without writing DB rows or audits.
- **`POST /api/v1/daily-sessions/{id:int}/export`**:
  1. **Phase A (Short TX #1)**: Locks `UserSecurity(Shared)` -> revalidates acting admin -> locks `DailySession(Exclusive)` -> validates `Closed`, cutoff passed, `RowVersion`, `PendingApprovalsCount == 0`, `ConfirmedOrdersCount > 0`, approval/payment ledger integrity -> captures immutable model + canonical fingerprint -> releases TX/locks.
  2. **Phase B (Out-of-TX Render)**: Renders PDF in memory. Renderer failures abort safely leaving `Status == Closed`.
  3. **Phase C (Short TX #2)**: Reacquires `UserSecurity(Shared)` + `DailySession(Exclusive)`, revalidates admin token/status (aborts if logged out/disabled), verifies `RowVersion` + live eligibility + `liveFingerprint == capturedFingerprint` (`409 SESSION_EXPORT_DATA_CHANGED` if mutated; unaffected by concurrent employee cash collection/reversal), commits `Status = Exported`, `ExportedAtUtc`, `ExportedByUserId`, and `DailySessionExported` audit atomically.
- **`GET /api/v1/daily-sessions/{id:int}/export/pdf`**: Read-only historical PDF download permitted for `Exported` and normal `Completed` sessions using strictly historical item and restaurant snapshots without mutating export timestamps or creating duplicate audit events. Rejects unexported and zero-order completed sessions (`409 HISTORICAL_EXPORT_UNAVAILABLE`).
  - *Limitation*: Generated PDF binaries are not stored in SQL Server tables in V1; downloads deterministically re-render equivalent business content. Byte-identical binary archival would require separate persistent blob storage in a future phase.

## 7. Daily Session Completion (`DailySessionCompletionService`)

`POST /api/v1/daily-sessions/{id:int}/complete` runs inside one atomic SQL Server transaction (`UserSecurity Shared -> DailySession Exclusive`):
- **Normal Mode (`AD-10`, `FIN-11`)**: Requires `Exported`, cutoff ended, `ConfirmedOrdersCount > 0`, `PendingApprovalsCount == 0`, valid approval/payment ledger, zero unpaid excess (blocks with `409 SESSION_COMPLETION_BLOCKED_UNPAID_EXCESS` + `OutstandingExcessErrorDetailDto`), `ReceiptConfirmed == true`, `RestaurantSettlementConfirmed == true`, and explicit `DeliveryFee >= 0` (`decimal(18,2)`). Sets `DeliveryFee`, `Status = Completed`, `CompletedAtUtc`, `CompletedByUserId`, and writes `DailySessionCompleted` (recording receipt/settlement confirmations in the audit payload since V1 schema stores no separate boolean columns for them).
- **ZeroOrder Mode (`AD-07`)**: Requires `Closed`, `ConfirmedOrdersCount == 0`, `PendingApprovalsCount == 0`, `DeliveryFee == 0m`, null export metadata, and non-fabricated confirmations. Preserves drafts, rejected orders, cancelled orders, and historical approvals untouched while writing `DailySessionZeroOrderCompleted`.
- **Financial Formulas**:
  - `CompanyShare = Min(OrderTotal, BasicBudget)` | `EmployeeShare = Max(0, OrderTotal - BasicBudget)`
  - `TotalMealCost = TotalCompanyFoodShare + TotalEmployeeExcess`
  - `CompanyTotalCost = TotalCompanyFoodShare + DeliveryFee` | `GrandTotal = TotalMealCost + DeliveryFee`
- **Post-Completion Protection**: Blocks further collections, reversals (`409 REVERSAL_BLOCKED_AFTER_COMPLETION`), delivery fee edits, approvals, order mutations, repeated completions, and session reopening.

## 8. Implemented Routes & Error Matrix

| Method & Route | Policy | Request / Query | Response |
|---|---|---|---|
| `GET /api/v1/daily-sessions/{id:int}/export/preview` | `AdminOnly` | — | `DailySessionExportPreviewDto` |
| `POST /api/v1/daily-sessions/{id:int}/export` | `AdminOnly` | `ConcurrencyCommandDto` | `application/pdf` (`Cache-Control: no-store`) |
| `GET /api/v1/daily-sessions/{id:int}/export/pdf` | `AdminOnly` | — | `application/pdf` (`Cache-Control: no-store`) |
| `POST /api/v1/daily-sessions/{id:int}/complete` | `AdminOnly` | `CompleteDailySessionRequestDto` | `DailySessionDetailDto` |

Canonical Error Codes: `VALIDATION_ERROR` (`400`), `RESOURCE_NOT_FOUND` (`404`), `AUTH_TOKEN_REVOKED` (`401`), `AUTH_ACCOUNT_DISABLED` / `AUTH_FORBIDDEN_ROLE` (`403`), `CONCURRENCY_CONFLICT` (`409`), `INVALID_SESSION_STATE_TRANSITION` (`409`), `SESSION_EXPORT_BLOCKED_PENDING_APPROVALS` (`409`), `SESSION_EXPORT_NO_CONFIRMED_ORDERS` (`409`), `HISTORICAL_EXPORT_UNAVAILABLE` (`409`), `SESSION_EXPORT_DATA_CHANGED` (`409`), `INVALID_COMPLETION_MODE` (`409`), `SESSION_COMPLETION_BLOCKED_UNPAID_EXCESS` (`409`), `FINANCIAL_LEDGER_INCONSISTENT` (`409`), `PDF_GENERATION_FAILED` (`500`).

## 9. Verification & API-12 Handoff

- **Solution Build (`MasnadFood.slnx`)**: `0` warnings, `0` errors.
- **`MasnadFood.ContractTests`**: `32 / 32` passed.
- **`MasnadFood.ApiTests`**: `121 / 121` passed (including `10` new aggregation/PDF unit tests and `5` multi-scenario SQL Server integration test suites).
- **`MasnadFood.DatabaseTests`**: `102 / 102` passed on `MasnadFood_Test`.
- **EF Core Migrations**: `0` pending model changes; `MasnadFood_Test` and `MasnadFood_Dev` remain at clean baseline.
- **Next Phase (API-12)**: Daily, weekly/monthly financial summary reports (`ReportsController`: 3 endpoints) and audit log query endpoints (`AuditLogsController`: 1 endpoint), plus continuous background scheduling in API-13 (`53` planned production endpoints total).
