# Mosnad Food — Frontend Integration Handover (`MosnadFood.Web`)

## 1. Architecture & Styling Preserved

- **`MosnadFood.Web`** runs **Blazor Web App (`@rendermode InteractiveServer`)** communicating server-to-server with **`MasnadFood.Api`** (`HttpClient` / typed API clients inside the server circuit — no browser-direct CORS required).
- **Approved Design System Location:** `MosnadFood.Web/wwwroot/css/design-system/` (`_primitives.scss`, `_dimensions.scss`, `_tokens.scss`, `_typography.scss`, `_mixins.scss`, `_components.scss`, `mosnadfood.scss`, compiled `mosnadfood.css` with `--mf-*` tokens and `.mf-*` RTL classes). Preserve intact.

---

## 2. Authentication, Session & Global Logout Flow

1. **Login (`POST /api/v1/auth/login`):** Submit `LoginRequestDto(userName, password)`. Store the returned JWT Bearer token **exclusively on the server** (protected memory/circuit session store or encrypted auth cookie — never `localStorage`).
2. **Mandatory Password Change (`MustChangePassword == true`):** If `LoginResponseDto.User.MustChangePassword` is `true`, redirect immediately to Change Password page (`POST /api/v1/auth/change-password`). All other protected endpoints return `403 AUTH_PASSWORD_CHANGE_REQUIRED` until completed.
3. **Authorization Guards (`GET /api/v1/auth/me`):** Always treat Blazor `<AuthorizeView>` as UX only. On `401 AUTH_TOKEN_EXPIRED` or `401 AUTH_TOKEN_REVOKED` (triggered by `/auth/logout` global `SecurityStamp` rotation or admin password reset), clear server circuit credentials and redirect to Login.

---

## 3. Data Serialization, Dates, Currency & Error Handling

- **JSON Options:** Reuse shared `ContractJsonSerializerOptions.Default` from `MasnadFood.Core`:
  - `camelCase` property names.
  - Strict string enums (e.g., `"Open"`, `"Confirmed"`, `"PendingApproval"`, `"Unpaid"`, `"Paid"`).
  - `DateOnly` (`yyyy-MM-dd`), `TimeOnly` (`HH:mm:ss`), and UTC `DateTimeOffset`.
- **Company Timezone & Cutoff UX:** Display countdowns/times formatted to **`Asia/Aden`** using `CurrentDailySessionDto.ServerUtcNow`, `OpeningTime`, and `ClosingTime` (`10:50 AM` cutoff, strict `< ClosingTime`).
- **Currency (YER):** Format `decimal` amounts cleanly (`#,##0` or `#,##0.00` ريال يمني); treat `DeliveryFee == null` explicitly as *"غير محددة بعد"* (company-paid outside employee budgets, never `"0"`).
- **ProblemDetails Parsing:** Every non-2xx API failure returns `ApiProblemDetails` (`errorCode`, `detail`, optional `errors` validation dictionary, `traceId`). Surface friendly Arabic messages keyed by `ApiErrorCodes`.

---

## 4. Concurrency, Idempotency & Binary PDF Downloads

- **Optimistic Concurrency (`RowVersion`):** Keep the exact Base64 `RowVersion` returned on `GET` / `PUT` / `POST` for `SystemSettingDto`, `FoodItemDto`, `OrderDetailDto`, `DailySessionDetailDto`. On `409 CONCURRENCY_CONFLICT`, prompt user to refresh state cleanly.
- **Double-Click & `OperationId` Idempotency:** Disable submit/collect/reverse buttons during active `async` submission AND generate a fresh client `Guid OperationId` per user financial action (`POST /orders/{id}/collection`, `POST /order-payments/{id}/reverse`). If a network timeout occurs, safely retry with the **exact same `OperationId`** (`IsIdempotentRetry = true` on server).
- **Pagination:** Use `PagedResponseDto<T>` (`page`, `pageSize <= 100`, `totalCount`, `totalPages`).
- **PDF Downloads (`POST /api/v1/daily-sessions/{id}/export`, `GET /api/v1/daily-sessions/{id}/export/pdf`):** Authorize server-side request with Bearer JWT, stream `byte[]` with content-type `application/pdf` to the Blazor file download bridge, and refresh session state afterward (`Exported` + updated `RowVersion`).

---

## 5. Reporting Limitations Consumer Guidance

- `DailyFinancialReportDto` and `PeriodFinancialReportDto.DailyBreakdown` return `FinancialCompletenessStatus.MissingSession` for any date without a persisted session (both historical missed operating days and future dates). Compare `BusinessDate` against `CurrentDailySessionDto.BusinessDate` when rendering future vs past indicators.
- Period `CompanyTotalCost` and `GrandTotal` return `null` whenever any session in the range lacks a `DeliveryFee` (`SessionsWithUnknownDeliveryFeeCount > 0`) or `SessionsCount == 0`.
