# Mosnad Food — API-04: ASP.NET Core API Foundation Guide

## 1. Project Structure (`MasnadFood.Api`)

```text
MasnadFood.Api/
├── Controllers/
│   └── HealthController.cs
├── Extensions/
│   ├── ServiceCollectionExtensions.cs
│   └── ApplicationBuilderExtensions.cs
├── Infrastructure/
│   ├── Configuration/
│   │   └── ApiOptions.cs
│   ├── Errors/
│   │   ├── ApiErrorCodes.cs
│   │   └── AppException.cs
│   ├── ExceptionHandling/
│   │   ├── ApiExceptionHandler.cs
│   │   ├── ApiProblemDetailsFactory.cs
│   │   └── ValidationErrorResponseFactory.cs
│   ├── Health/
│   │   ├── IDatabaseReadinessChecker.cs
│   │   └── SqlServerReadinessChecker.cs
│   └── Logging/
│       └── RequestCorrelationMiddleware.cs
├── Program.cs
├── appsettings.json
└── appsettings.Development.json
```

## 2. Dependency Injection & Lifetimes

Registered via `AddApiFoundation(builder.Configuration)` in [ServiceCollectionExtensions.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Extensions/ServiceCollectionExtensions.cs):
- Options Pattern (`ApiOptions`, `RequestLimitsOptions`, `ApiRateLimitingOptions`, `HealthOptions`) with `ValidateDataAnnotations().ValidateOnStart()`.
- `AddPersistence(configuration)` registers `TimeProvider.System` via `TryAddSingleton`, singleton EF Core interceptors, and scoped `ApplicationDbContext` (`MasnadFood.EF`).
- Scoped `IDatabaseReadinessChecker -> SqlServerReadinessChecker` (never captive inside a singleton).
- Built-in MVC Controllers sharing `ContractJsonSerializerOptions`, `AddProblemDetails()`, `AddExceptionHandler<ApiExceptionHandler>()`, `AddRateLimiter(...)`, and `.NET 10` built-in `AddOpenApi("v1", ...)`.

## 3. Configuration & Secret Management

- **`appsettings.json`:** Contains non-sensitive defaults (`Api`, `RequestLimits`, `RateLimiting`, `Health`) and an empty `"DefaultConnection": ""` placeholder. Never commit SQL passwords, JWT signing keys, or default admin credentials.
- **Local Development Startup & User Secrets:**
  ```powershell
  dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Server=localhost;Database=MasnadFood_Dev;Trusted_Connection=True;TrustServerCertificate=True;" --project "MasnadFood.Api/MasnadFood.Api.csproj"
  dotnet run --project "MasnadFood.Api/MasnadFood.Api.csproj" --launch-profile https
  ```
  Alternatively, set `ConnectionStrings__DefaultConnection` as an environment variable. Missing connection strings throw an explicit `InvalidOperationException` at startup without leaking secrets.

## 4. Shared JSON Serialization & Error Responses

- Both HTTP minimal writers and MVC controllers use `ContractJsonSerializerOptions.Configure`: `camelCase`, `JsonNumberHandling.Strict`, strict string-only enums (`allowIntegerValues: false`), `DateOnly` (`yyyy-MM-dd`), `TimeOnly` (`time(0)`), UTC `DateTimeOffset`, and Base64 `RowVersion` (`8 bytes`).
- Validation errors (`InvalidModelStateResponseFactory`) and unhandled exceptions (`ApiExceptionHandler`) emit `ApiProblemDetails` (`application/problem+json`) with `type`, `title`, `status`, `detail`, `instance`, `errorCode`, `traceId`, optional sanitized `errors`, and `details`.
- Sensitive fields (`password`, `token`, `secret`, etc.) are sanitized from validation messages, and stack traces/SQL exceptions are never exposed in responses.

## 5. Middleware Pipeline Order

Configured in [ApplicationBuilderExtensions.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Extensions/ApplicationBuilderExtensions.cs) (updated in API-05):
1. `UseExceptionHandler()` — outermost wrapper catching all downstream faults safely.
2. `UseMiddleware<RequestCorrelationMiddleware>()` — emits `X-Trace-Id` and logs method, path, status, duration, and trace ID safely.
3. `UseHsts()`, non-HTTPS sensitive-route rejection (`426` when `RequireHttpsForSensitiveEndpoints` is active outside Development), and `UseHttpsRedirection()`.
4. Baseline security headers (`X-Content-Type-Options: nosniff`, `Referrer-Policy: no-referrer`).
5. `UseStatusCodePages(...)` — formats empty error status responses (`404`/`405`) as `ApiProblemDetails`.
6. `UseRouting()` — resolves endpoints before authentication/rate-limit evaluation.
7. `UseAuthentication()` — validates JWT Bearer signature, claims, and live DB state before rate-limit user partitioning.
8. `UseRateLimiter()` — enforces `GlobalLimiter` (`user:{sub}` for authenticated callers, `ip:{addr}` for anonymous) plus `"login"` policy on `POST /api/v1/auth/login`.
9. `UseAuthorization()` — enforces `AllowPasswordChange`, `AuthenticatedActiveUser` (default/fallback), `ActiveEmployee`, and `AdminOnly`.
10. `MapOpenApi().AllowAnonymous()` (Development only) & `MapControllers()`.

## 6. Rate Limiting & Trusted Proxies

- **Technical Default Recommendations (`RateLimiting` section):**
  - `"general-api"`: `120` requests / `60` seconds per IP, `QueueLimit = 0`.
  - `"login"`: `10` requests / `60` seconds per IP, `QueueLimit = 0` (reserved for `API-05` `AuthController`).
- Partitioning uses `HttpContext.Connection.RemoteIpAddress` directly. Untrusted `X-Forwarded-For` headers are **ignored** unless `ForwardedHeadersOptions` with explicit `KnownProxies`/`KnownNetworks` is configured for a reverse proxy. IP rate limiting complements—never replaces—Identity lockout in `API-05`.
- No permissive CORS is enabled because `MosnadFood.Web` communicates from the server (`InteractiveServer`).

## 7. Health Endpoints & OpenAPI

- `GET /api/v1/health/live`: Anonymous, zero DB dependency, `200 OK` (`HealthStatusDto`).
- `GET /api/v1/health/ready`: Anonymous, bounded read-only `CanConnectAsync` check (`ReadinessTimeoutSeconds = 3`, optional `CheckPendingMigrations = false`), `200 OK` or `503 SERVICE_UNAVAILABLE` without SQL/connection string leaks.
- **OpenAPI:** Exposed at `/openapi/v1.json` in `Development` only; unavailable (`404`) in `Production`.

## 8. Implemented Modules & Documentation

- **API-05 (Authentication & Authorization):** JWT Bearer authentication, live `SecurityStamp` fingerprint revocation, `AllowPasswordChange` / `AuthenticatedActiveUser` / `ActiveEmployee` / `AdminOnly` policies, `bootstrap-admin` CLI, and 4 `/api/v1/auth/*` endpoints. See [Authentication.md](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/docs/Authentication.md).
- **API-06 (Administration & Menu Management):** `EmployeesController` (`6`), `SystemSettingsController` (`2`), `FoodCategoriesController` (`4`), and `FoodItemsController` (`8`) alongside same-day `AD-06` eligibility and shared `sp_getapplock` concurrency protocol. See [Administration.md](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/docs/Administration.md).
- **API-12 (Financial Reports & Audit Logs):** `ReportsController` (`3`), `AuditLogsController` (`1`), bounded `366`-day reporting with chronological `Shared` `DailySession` locks on active/uncompleted sessions, and `AuditJsonSanitizer`. See [ReportsAndAudit.md](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/docs/ReportsAndAudit.md).
- **API-13 (Automatic Daily Session Scheduler):** Native `BackgroundService` (`DailySessionScheduler`), `DailySessionSchedulerOptions`, thread-safe `DailySessionSchedulerState`, and `DailySessionSchedulerHealthCheck` reusing `DailySessionLifecycleService` (production endpoint count preserved at `53`). See [BackgroundJobs.md](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/docs/BackgroundJobs.md).
- `MosnadFood.Web` interactive pages remain planned for API-14+.

## 9. Running API Foundation Tests

```powershell
dotnet test "tests/MasnadFood.ApiTests/MasnadFood.ApiTests.csproj" --verbosity normal
```
