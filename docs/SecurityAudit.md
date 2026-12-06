# Mosnad Food — Final Security Audit Report

## 1. Executive Security Summary

All critical authentication, authorization, IDOR/BOLA, mass-assignment, input validation, SQL injection, and plaintext secret-tracking controls were audited across `MasnadFood.Api`, `MasnadFood.EF`, and `MasnadFood.Core`:

- **0 vulnerable NuGet packages** (`dotnet list MasnadFood.slnx package --vulnerable --include-transitive`).
- **Plaintext Credential Finding Resolved in Working Tree (Rotation Required for Historical Commit):** Commit `eb5036f` in repository history introduced plaintext SQL credentials into `MasnadFood.Api/appsettings.json` and `MasnadFood.EF/Data/ApplicationDbContextFactory.cs`. Both files have been sanitized in the current workspace (`appsettings.json` cleared to `""`; real credential moved into local `MasnadFood.Api` User Secrets outside Git; `FallbackConnection` set to `null`). **Database credential rotation on the remote hosting account is required before production launch.**

---

## 2. Authentication & Token Security Verification

- **Hashing & Timing Equalization (`AuthService.cs`):** Passwords use ASP.NET Core Identity v3 PBKDF2. Unknown usernames execute a constant dummy verification against a pre-hashed placeholder (`TimingMitigationDummyHash`) to reduce timing disparity (`401 AUTH_INVALID_CREDENTIALS` without username/lockout enumeration).
- **JWT Structure (`JwtTokenService.cs`, `JwtBearerConfiguration.cs`):** HS256 signed with distinct `Jwt:SigningKey` (>= 32 bytes, sequential/weak key checks) and separate `Jwt:TokenVersionFingerprintKey` HMAC-SHA256 computing claim `tvfp`. **Raw `SecurityStamp` is never emitted in JWT claims or HTTP responses.**
- **Live Revocation & State Enforcement (`ActiveUserAuthorizationHandler.cs`):** Every authorized request validates `IsActive`, `MustChangePassword` (except `/auth/change-password`, `/auth/logout`, `/auth/me`), live `SecurityStamp` HMAC fingerprint (`401 AUTH_TOKEN_REVOKED`), and live role membership (`AdminOnly`, `ActiveEmployee`, `AuthenticatedActiveUser`).
- **Rate Limiting:** Fixed-window `general-api` (`120 req/60s` keyed by verified user `sub` or `RemoteIpAddress`, never trusting unconfigured `X-Forwarded-For`) and `login` (`10 req/60s`).

---

## 3. Endpoint Authorization Matrix

| Role / Caller State | Health | `/auth/login` | `/auth/change-password`, `/logout`, `/me` | `/daily-sessions/current`, `/food-categories`, `/food-items*` (read) | `/orders/my-*`, `/orders/{ownId}` | `/orders/{otherId}` | All Admin Routes (`/employees`, `/system-settings`, Menu write, `/approvals/*`, `/order-payments/*`, `/export*`, `/complete`, `/reports/*`, `/audit-logs`) |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| **Anonymous** | `200`/`503` | `200`/`401`/`423` | `401` | `401` | `401` | `401` | `401` |
| **MustChangePassword** | `200`/`503` | — | `200`/`204` | `403` | `403` | `403` | `403` |
| **Disabled (`!IsActive`)** | `200`/`503` | `403` (valid pwd) / `401` | `403` | `403` | `403` | `403` | `403` |
| **Revoked Token (`logout`/reset)** | `200`/`503` | — | `401` | `401` | `401` | `401` | `401` |
| **Active `Employee`** | `200`/`503` | — | `200`/`204` | `200` (active menu only) | `200` | **`403`** (`AUTH_RESOURCE_FORBIDDEN`) | **`403`** (`AUTH_FORBIDDEN_ROLE`) |
| **Active `Admin`** | `200`/`503` | — | `200`/`204` | `200` (full catalog) | `200` (personal only) | `200` (read detail) | `200`/`201`/`204` |

---

## 4. OWASP API Security Top-10 Controls

- **BOLA / IDOR:** Personal order endpoints strictly use `ICurrentUserService.GetRequiredUserId()` (`sub`). Administrators can never create/revise/cancel an order on behalf of another employee (`OrdersService`). `GET /orders/{id}` verifies ownership or Admin role (`403 AUTH_RESOURCE_FORBIDDEN`).
- **Mass Assignment & Strict Contracts:** Dedicated sealed request/response records isolate all entities; `JsonNumberHandling.Strict` rejects unexpected coercions and numeric enum injection.
- **SQL Injection:** All EF queries use strongly typed LINQ parameterization. Raw SQL (`sp_getapplock`, test cleanup) uses `SqlParameter` exclusively.
- **Excessive Consumption & Bounded Limits:** Request body limit (`1 MB`), headers limit (`32 KB`), pagination ceiling (`PageSize <= 100`), bounded reporting window (`<= 366` days), bounded PDF limits (`MaxItemsCount = 5000`, `MaxPages = 100`, `MaxPdfBytes = 10 MB`).
- **Safe Error & File Responses:** Non-dev `ApiExceptionHandler` strips stack traces/SQL internals; PDF downloads enforce `Cache-Control: no-store, no-cache, must-revalidate`; `AuditJsonSanitizer` scrubs secret-bearing keys, embedded JWTs, and connection passwords at read time without mutating immutable rows.
