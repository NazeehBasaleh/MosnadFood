# Mosnad Food — Frontend Architecture (FE-01)

## 1. Overview and Runtime Model

- **Project:** `MosnadFood.Web`
- **Framework:** ASP.NET Core Blazor Web App on `.NET 10` using `@rendermode InteractiveServer` (`App.razor`, `Routes.razor`, `Program.cs`).
- **Direction & Typography:** Arabic RTL (`<html lang="ar" dir="rtl">`), Bootstrap 5 RTL (`bootstrap.rtl.min.css`), Google Font `Readex Pro`, and scoped `.mf-app` design system (`wwwroot/css/design-system/mosnadfood.css`).
- **Clean Boundary Rule:** `MosnadFood.Web` references **only** `MasnadFood.Core` for shared contracts, enums, validation attributes, and `ContractJsonSerializerOptions.Default`. It does **not** reference `MasnadFood.EF`, `MasnadFood.Api`, or SQL Server connection strings.

---

## 2. Folder & Responsibility Architecture

```text
MosnadFood.Web/
├── Configuration/
│   └── ApiClientOptions.cs           # Strongly-typed API options (BaseUrl, Timeouts, Dev diagnostics)
├── Extensions/
│   └── ServiceCollectionExtensions.cs # DI registration, ValidateOnStart, IHttpClientFactory pipeline
├── Services/
│   ├── Api/
│   │   ├── ApiResult.cs              # ApiResult, ApiResult<T>, BinaryFileResponse (PDF)
│   │   ├── HealthApiClient.cs        # Anonymous /api/v1/health/{live,ready} client
│   │   ├── IApiClient.cs             # Server-side JSON & binary HTTP abstraction
│   │   ├── IHealthApiClient.cs
│   │   ├── MosnadApiClient.cs        # IHttpClientFactory client + strict ContractJsonSerializerOptions
│   │   ├── OperationSafetyContext.cs # IdempotentOperationTracker & AsyncSubmitGuard
│   │   └── QueryStringBuilder.cs     # DateOnly, UTC DateTimeOffset, Enum, Paged query formatting
│   ├── Auth/
│   │   ├── AuthSessionState.cs       # Immutable circuit auth snapshot
│   │   ├── BearerTokenHandler.cs     # Applies token from HttpRequestMessage.Options only
│   │   ├── CircuitAuthSessionAccessor.cs # Scoped per SignalR circuit (no singleton/browser JWT)
│   │   └── IAuthSessionAccessor.cs
│   └── Errors/
│       ├── ApiError.cs               # Normalized Arabic UI error contract
│       ├── ApiErrorCategory.cs
│       ├── ApiErrorCodeCatalog.cs    # Mirrors backend ApiErrorCodes strings
│       └── ArabicApiErrorMapper.cs   # Maps RFC 9457 ApiProblemDetails & transport errors
├── Components/
│   ├── App.razor                     # <html lang="ar" dir="rtl">, Bootstrap RTL, .mf-app
│   ├── Routes.razor
│   ├── Layout/
│   └── Pages/
└── wwwroot/css/design-system/        # Dart Sass modular design system (--mf-*, .mf-*)
```

---

## 3. Dual-Portal Product Architecture Inside One App

`MosnadFood.Web` delivers a cohesive corporate lunch platform organized into three route zones sharing one authentication boundary and one visual identity:

1. **Authentication Zone (`/auth/*`)**
   - Public entry (`/auth/login`) and mandatory temporary-password rotation (`/auth/change-password`).
   - Enforces backend `MustChangePassword` before routing to either portal.

2. **Employee Daily Lunch Portal (`/employee/*`, Mobile-First RTL)**
   - Optimized for fast daily ordering before `10:50 AM Asia/Aden` cutoff on mobile and desktop viewports.
   - Primary workflows: live daily session status + countdown, menu browsing by category, cart & budget progress meter (`BasicBudget` vs `AllowedBudgetExcess` vs `EmployeeShare`), draft/submit/revise/cancel order, and personal order/excess history.
   - Serves **both** `Employee` and `Admin` users when ordering personal daily lunch.

3. **Administrative Operations Portal (`/admin/*`, Desktop-First RTL + Quick Portal Switch)**
   - Designed for HR/Operations Administrators with collapsible RTL navigation rail (`260px`) and high-density `.mf-table` / split approval panels.
   - Seamless top-bar switcher between **بوابة الإدارة** (`/admin/dashboard`) and **طلبي الشخصي** (`/employee/today`) without re-authenticating because an `Admin` also holds personal meal ordering capability (`RoleNames.Admin`).
   - Primary workflows: dashboard, employees & eligibility, categories & menu items, system settings, daily session lifecycle, pending excess approvals (highlighting `IsSelfApproval`), cash collection & ledger reversals, restaurant aggregated PDF export & session completion, financial daily/period/employee reports, and audit logs.

---

## 4. Blazor Interactive Server Authentication & Security Architecture (Designed for FE-03)

- **Strict Server-Side Token Custody:** Backend JWT (`LoginResponseDto.AccessToken`) stays strictly in server process memory inside circuit-scoped `CircuitAuthSessionAccessor` (or ASP.NET Core encrypted server auth cookie / circuit store), **never** written to browser `localStorage`, `sessionStorage`, or JS-readable cookies.
- **No Singleton User State:** Auth session (`IAuthSessionAccessor`), API client (`IApiClient`), and idempotency tracker (`IdempotentOperationTracker`) are registered `Scoped` per Blazor SignalR circuit so concurrent users never cross-contaminate tokens or `OperationId`s.
- **No Pooled `IHttpClientFactory` Handler Scope Leak:** Because `IHttpClientFactory` creates message handlers in its own pooled DI scope, `BearerTokenHandler` reads the access token from `HttpRequestMessage.Options` (`BearerTokenHandler.AccessTokenOptionKey`) attached per request by the circuit-scoped `MosnadApiClient`, guaranteeing strict circuit isolation.
- **Prerender & Navigation Safety:** Interactive routes check authentication and `MustChangePassword` state after circuit attachment (or via ASP.NET Core `AuthenticationStateProvider` backed by HttpOnly encrypted server session cookie if full-page reload persistence is enabled in FE-03). During pre-render, unauthenticated SSR never triggers privileged backend mutations or leaks internal state.
- **Zero Secrets in Client Markup:** `ApiClientOptions` contains only API URL and timeout values; SQL Server connection strings remain strictly outside `MosnadFood.Web`.

---

## 5. Planned FE-02 Shared UI Component Inventory

Before building Employee (FE-04+) and Admin (FE-06+) screens, FE-02 will establish reusable Blazor components directly on top of `--mf-*` tokens and `.mf-*` primitives in `MosnadFood.Web/wwwroot/css/design-system/`:

| Component | Purpose | Foundation Backing |
| :--- | :--- | :--- |
| `AppShell` / `PortalNavLayout` | Responsive RTL shell supporting Employee mobile bar + Admin desktop sidebar + Admin/Employee portal switcher | `.mf-app`, `--mf-brand-gradient`, `--mf-bg-surface` |
| `StatusBadge` | Maps `DailySessionStatus`, `SessionOperationalStatus`, `OrderStatus`, `ExcessPaymentStatus`, `ApprovalDecision`, `FinancialCompletenessStatus` to `.mf-badge--*` | `MasnadFood.Core.Enums` & `DailySessionContracts` |
| `MoneyDisplay` | Renders amounts with `tabular-nums`, explicit currency `YER` (`ر.ي`), and distinct visual treatment for company share vs employee excess | `SystemDefaults.CurrencyCode`, `@include mf-tabular-nums` |
| `ApiErrorBanner` / `FieldValidationSummary` | Displays localized `ApiError.UserMessageAr`, clickable retry when `IsRetryable`, re-login prompt when `RequiresReauthentication`, conflict refresh button when `IsConcurrencyConflict`, and optional `TraceId` copy | `ApiError`, `ArabicApiErrorMapper` |
| `SessionCountdownBanner` | Server-synced (`ServerUtcNow`, `RemainingSecondsToClose`, `Asia/Aden`) live status & cutoff warning without trusting browser clock for authority | `CurrentDailySessionDto` |
| `BudgetMeter` | Stacked bar showing `OrderTotal`, `BasicBudget`, `AllowedBudgetExcess`, `CompanyShare`, and `ProjectedEmployeeShare` / `EmployeeShare` | `OrderFinancialSummaryDto` |
| `ConfirmActionModal` | Accessible RTL confirmation dialog integrating `AsyncSubmitGuard` for destructive/financial actions (cancel order, approve/reject, collect, reverse, complete session) | `AsyncSubmitGuard` |
| `DataPager` & `EmptyStateCard` | Standardized Arabic pagination bound to `PagedResponseDto<T>` (`Page`, `PageSize`, `TotalCount`, `TotalPages`) + loading skeletons | `PagedResponseDto<T>` |
