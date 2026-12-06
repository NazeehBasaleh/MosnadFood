# Mosnad Food — Frontend API Integration Guide (FE-01)

## 1. Configuration & Startup Validation

`MosnadFood.Web` configures backend API connectivity through `ApiClientOptions` (`MosnadFood.Web/Configuration/ApiClientOptions.cs`), registered via `AddFrontendApiIntegration` (`MosnadFood.Web/Extensions/ServiceCollectionExtensions.cs`):

- **Primary Section:** `ApiClient` (`BaseUrl`, `TimeoutSeconds` `[5..120]`, `PdfTimeoutSeconds` `[10..180]`, `IncludeDiagnosticDetailsInDevelopment`)
- **Backward-Compatible Key:** falls back cleanly to root `ApiBaseUrl` when `ApiClient:BaseUrl` is empty (e.g., `"ApiBaseUrl": "https://mosnadfoodapi.runasp.net"`).
- **Startup Guard:** `ValidateDataAnnotations().ValidateOnStart()` guarantees an invalid or missing `BaseUrl`, non-HTTP/HTTPS scheme, or embedded URL credentials/query/fragment fails immediately on startup.
- **No Database Secrets:** `MosnadFood.Web` contains zero SQL Server connection strings and does not reference `MasnadFood.EF`.

---

## 2. Serialization & Transport Rules (`MosnadApiClient`)

- **Shared Serializer:** Uses `ContractJsonSerializerOptions.Default` from `MasnadFood.Core.Contracts.Common`:
  - `camelCase` property naming and dictionary keys
  - `JsonNumberHandling.Strict`
  - Strict string-only enum serialization/deserialization (rejects raw integers)
  - Built-in support for `DateOnly` (`yyyy-MM-dd`), `TimeOnly`, UTC `DateTimeOffset`, `decimal`, and Base64 `RowVersion` strings
- **Typed Query Formatting (`QueryStringBuilder`):** Formats `DateOnly` as `yyyy-MM-dd`, UTC `DateTimeOffset` as ISO-8601 `"O"`, enums via name, and skips null/blank filter values.
- **Per-Request Cancellation & Split Timeouts:** `HttpClient` `"MosnadApi"` sets `Timeout = Timeout.InfiniteTimeSpan`, while `MosnadApiClient` applies linked `CancellationTokenSource` timeouts per operation type (`TimeoutSeconds` for JSON APIs, `PdfTimeoutSeconds` for binary PDF export/download), cleanly distinguishing caller cancellation from network timeouts.
- **Strict Non-Idempotent Safety:** `MosnadApiClient` configures **zero automatic HTTP retries**. Mutations (`POST`, `PUT`, `PATCH`, `DELETE`) never blindly retry on `503`, `429`, or timeout.

---

## 3. RFC 9457 Error Handling & Arabic UI Mapping

All non-2xx responses are parsed cleanly as `ApiProblemDetails` and translated by `ArabicApiErrorMapper` into `ApiError`:

| HTTP Status | Primary ErrorCode Examples | `ApiErrorCategory` | Frontend UI Behavior |
| :--- | :--- | :--- | :--- |
| `400` | `VALIDATION_ERROR`, `AUTH_WEAK_PASSWORD` | `Validation` | Display Arabic summary + bind `SafeFieldErrors` onto matching form controls. |
| `401` | `AUTH_UNAUTHORIZED`, `AUTH_TOKEN_EXPIRED`, `AUTH_TOKEN_REVOKED`, `AUTH_INVALID_CREDENTIALS` | `Unauthorized` | When `RequiresReauthentication == true`, `MosnadApiClient` clears `IAuthSessionAccessor` and redirects to `/auth/login`. |
| `403` | `AUTH_PASSWORD_CHANGE_REQUIRED`, `AUTH_ACCOUNT_DISABLED`, `AUTH_FORBIDDEN_ROLE`, `AUTH_RESOURCE_FORBIDDEN` | `Forbidden` | Redirect to `/auth/change-password` if `RequiresPasswordChange`; otherwise render Arabic access notice. |
| `404` | `RESOURCE_NOT_FOUND`, `PAYMENT_NOT_FOUND` | `NotFound` | Render empty/not-found state with navigation back to list. |
| `409` | `CONCURRENCY_CONFLICT`, `ORDER_REVISION_CONFLICT`, `MENU_PRICE_CHANGED`, `OPERATION_ID_CONFLICT`, `EXCESS_ALREADY_COLLECTED` | `Conflict` | Prompt user to refresh state (`IsConcurrencyConflict`); for `IsMenuPriceChanged`, reload `/api/v1/menu` and update expected item prices. |
| `422` | `ORDER_CUTOFF_PASSED`, `ORDER_EXCEEDS_MAX_LIMIT`, `SESSION_EXPORT_BLOCKED_PENDING_APPROVALS`, `SESSION_COMPLETION_BLOCKED_UNPAID_EXCESS` | `DomainRule` | Render domain explanation banner preserving `TraceId` when needed. |
| `423` | `AUTH_LOCKED_OUT` | `Locked` | Inform user account is temporarily locked. |
| `429` | `RATE_LIMIT_EXCEEDED` | `RateLimited` | Mark `IsRetryable = true`; allow user-triggered retry after brief pause. |
| `500` / `503` | `INTERNAL_SERVER_ERROR`, `SERVICE_UNAVAILABLE`, `PDF_GENERATION_FAILED` | `Unexpected` / `ServiceUnavailable` | Never expose stack traces or raw internals; display Arabic banner + optional `TraceId`. |

---

## 4. Concurrency, Revision, Financial Idempotency & PDF Binary Rules

1. **Optimistic Concurrency (`RowVersion`):** Every update/cancel/approval/collection/setting/completion command carries the latest Base64 `RowVersion` returned from the most recent GET response.
2. **Order Revision Guard (`OrderRevision` / `ExpectedOrderRevision`):** Approval (`OrderApprovalDecisionRequestDto`) and cash collection (`CollectOrderExcessRequestDto`) pass exact revision numbers so concurrent edits by an employee immediately trigger safe conflict detection (`409`).
3. **Client-Side Financial Idempotency (`IdempotentOperationTracker`):**
   - `BuildCollectRequest(...)` and `BuildReverseRequest(...)` cache a single `Guid OperationId` per logical `(orderId, expectedOrderRevision)` or `paymentId` inside the scoped Blazor circuit.
   - If a network failure or timeout occurs and the administrator retries the exact same submission, the **same** `OperationId` is re-sent so the backend executes idempotently or returns `IsIdempotentRetry = true`.
   - Upon completion (`CompleteCollect` / `CompleteReverse`), the key clears so any later distinct operation issues a brand-new `OperationId`.
4. **Double-Click Submit Protection (`AsyncSubmitGuard`):** Components wrap async form/button actions with `AsyncSubmitGuard.TryExecuteAsync(...)` to disable re-entry while awaiting HTTP responses.
5. **Corporate PDF Downloads (`BinaryFileResponse`):**
   - `POST /api/v1/daily-sessions/{id}/export-pdf` and `GET /api/v1/daily-sessions/{id}/export-pdf/download` use `PostBinaryAsync` / `GetBinaryAsync`.
   - `MosnadApiClient` sends `Accept: application/pdf, application/problem+json`, verifies non-empty `application/pdf` payload, sanitizes `Content-Disposition` filename via `Path.GetFileName`, and streams safely for browser download in FE-08.
