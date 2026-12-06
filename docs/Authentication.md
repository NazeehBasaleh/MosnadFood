# Mosnad Food — API-05: Authentication & Authorization Guide

## 1. Overview
`MasnadFood.Api` implements stateless HTTP bearer authentication backed by **ASP.NET Core Identity** (`ApplicationUser`, `ApplicationRole`) and **live SQL Server security validation** on every protected request. Cookie authentication is **not** enabled on the REST API.

## 2. Identity Security Defaults (`IdentitySecurity`)
Configured via strongly typed `IdentitySecurityOptions` (`ValidateDataAnnotations().ValidateOnStart()`) in [JwtOptions.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Security/JwtOptions.cs):
- **Minimum Password Length:** `7` characters (`RequiredLength = 7`).
- **Maximum Accepted Input Length:** `128` characters (`PasswordMaxLength = 128`, aligned with `PasswordPolicyAttribute` across Core/Api/Web).
- **Simplified Character Policy:** `RequiredUniqueChars = 1`, `RequireDigit = false`, `RequireLowercase = false`, `RequireUppercase = false`, `RequireNonAlphanumeric = false`. Numeric-only ASCII passwords (e.g., `1234567`) are permitted; Arabic letters and Arabic-Indic / Extended Arabic-Indic digits (`٠-٩`, `۰-۹`) are rejected via `ArabicPasswordValidator` and `[PasswordPolicy]` across employee creation, password reset, password change, and `bootstrap-admin`.
- **Verification Invariant:** Passwords are **never trimmed or altered** prior to `UserManager.CheckPasswordAsync` or `ChangePasswordAsync`.
- **Account Lockout:** Enabled for all accounts (`MaxFailedAccessAttempts = 5`, `DefaultLockoutSeconds = 900` = 15 minutes). Failed access counters reset upon successful login.

## 3. JWT Options & Secret Management (`Jwt`)
Bound to `JwtOptions` (`ValidateDataAnnotations().ValidateOnStart()`):
- `Issuer`: `"MasnadFood.Api"`
- `Audience`: `"MosnadFood.Web"`
- `AccessTokenLifetimeMinutes`: `60` (range `5..1440`)
- `ClockSkewSeconds`: `30` (range `0..300`)
- `SigningKey`: HS256 symmetric signing key (minimum 32 UTF-8 bytes / 256 bits; rejects placeholders and low entropy).
- `TokenVersionFingerprintKey`: Separate HMAC-SHA256 key (minimum 32 UTF-8 bytes / 256 bits) **strictly distinct** from `SigningKey`.

Configure secrets externally (never commit them into `appsettings*.json`):
```powershell
dotnet user-secrets set "Jwt:SigningKey" "<random-32+-char-key>" --project "MasnadFood.Api/MasnadFood.Api.csproj"
dotnet user-secrets set "Jwt:TokenVersionFingerprintKey" "<distinct-random-32+-char-key>" --project "MasnadFood.Api/MasnadFood.Api.csproj"
```
In deployment, provide `Jwt__SigningKey` and `Jwt__TokenVersionFingerprintKey` via environment variables or a secret store.

## 4. JWT Claims & Algorithm Enforcement
`JwtTokenService` issues **HS256** (`SecurityAlgorithms.HmacSha256`) tokens with inbound WS-Federation claim mapping disabled (`MapInboundClaims = false`):
- `sub`: Authenticated `ApplicationUser.Id` (`Guid`, format `"D"`).
- `jti`: Unique token identifier (`Guid`).
- `iat`: Issuance timestamp (Unix epoch seconds via `TimeProvider`).
- `exp`: Expiration timestamp (`AccessTokenLifetimeMinutes`).
- `role`: Role membership strings (`Admin`, `Employee`).
- `tv`: Derived HMAC-SHA256 token-version fingerprint.

Omitted by design: `UserName` (unnecessary PII in tokens; returned over authenticated `/auth/login` and `/auth/me`), `Email`, `PhoneNumber`, `PasswordHash`, raw `SecurityStamp`, and secret keys.

## 5. Token-Version Fingerprint & Live Validation (`SecurityStamp`)
- `TokenVersionFingerprintService` computes `HMACSHA256(TokenVersionFingerprintKey, $"masnad-tv-v1:{userId:D}:{securityStamp}")` encoded in Base64Url and verifies using `CryptographicOperations.FixedTimeEquals`. Raw `SecurityStamp` is never exposed.
- On every protected request (`ConfigureJwtBearerOptions.OnTokenValidated`), a single scoped read-only EF Core query verifies:
  1. `sub` and `jti` are valid non-empty `Guid`s and `tv` is present.
  2. The account exists in `AspNetUsers`.
  3. `IsActive == true` (disabled accounts fail with `403 AUTH_ACCOUNT_DISABLED`).
  4. `tv` matches the current `SecurityStamp` fingerprint (rotations fail with `401 AUTH_TOKEN_REVOKED`).
  5. Live DB roles replace any stale JWT `role` claims on `HttpContext.User`.
  6. Server-verified `MustChangePassword` is stored in `HttpContext.Items` for policy evaluation.
- Database connectivity failures during token validation **fail closed** with `503 SERVICE_UNAVAILABLE` (`ApiProblemDetails`), never masquerading as invalid credentials.

## 6. Global Logout (`AD-08`) & Token Lifecycle
- Mosnad Food V1 uses short-lived (`60`-minute) access tokens with **no refresh-token or device-session tables**.
- `POST /api/v1/auth/logout` rotates `ApplicationUser.SecurityStamp` and writes a `UserLoggedOut` `AuditLog` inside one database transaction, immediately revoking all active tokens for that user across all devices.
- `POST /api/v1/auth/change-password` executes password update, `MustChangePassword = false`, `SecurityStamp` rotation, and `PasswordChanged` `AuditLog` insertion atomically before issuing a fresh JWT.

## 7. Mandatory Password Change & Authorization Policies
Registered in [ServiceCollectionExtensions.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Extensions/ServiceCollectionExtensions.cs) with fail-closed `DefaultPolicy` and `FallbackPolicy`:

| Policy | Identity + Active + Valid `tv` | `MustChangePassword == false` | Required Role(s) | Intended Usage |
| :--- | :--- | :--- | :--- | :--- |
| `AllowPasswordChange` | Required | Not required | Any | `/api/v1/auth/me`, `/change-password`, `/logout` |
| `AuthenticatedActiveUser` *(Fallback/Default)* | Required | Required (`403 AUTH_PASSWORD_CHANGE_REQUIRED`) | Any | Menu/session read endpoints |
| `ActiveEmployee` | Required | Required | `Employee` or `Admin` | Personal meal ordering endpoints (Admins order only for themselves) |
| `AdminOnly` | Required | Required | `Admin` (`403 AUTH_FORBIDDEN_ROLE`) | Administration, approvals, collection, reports |

Anonymous access (`[AllowAnonymous]`) is limited to `GET /api/v1/health/live`, `GET /api/v1/health/ready`, `POST /api/v1/auth/login`, and Development-only `/openapi/v1.json`.

## 8. Authentication Endpoints & Anti-Enumeration
- `POST /api/v1/auth/login`: `[AllowAnonymous]`, `[EnableRateLimiting(RateLimitPolicies.Login)]`. Wrong credentials against nonexistent, active, disabled, or locked accounts always return identical `401 AUTH_INVALID_CREDENTIALS`. Disabled (`403 AUTH_ACCOUNT_DISABLED`) and locked-out (`423 AUTH_LOCKED_OUT`) states are disclosed only when valid credentials are demonstrated.
- `POST /api/v1/auth/change-password`: `[Authorize(Policy = SecurityPolicies.AllowPasswordChange)]`.
- `POST /api/v1/auth/logout`: `[Authorize(Policy = SecurityPolicies.AllowPasswordChange)]` -> `204 No Content`.
- `GET /api/v1/auth/me`: `[Authorize(Policy = SecurityPolicies.AllowPasswordChange)]` -> `CurrentUserDto`.

## 9. Rate Limiting & Middleware Pipeline Order
Pipeline order in [ApplicationBuilderExtensions.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Extensions/ApplicationBuilderExtensions.cs):
`UseExceptionHandler` -> `RequestCorrelationMiddleware` -> `UseHsts` & `RequireHttpsForSensitiveEndpoints` (`426` over HTTP in non-Dev) & `UseHttpsRedirection` -> Security Headers -> `UseStatusCodePages` -> `UseRouting` -> `UseAuthentication` -> `UseRateLimiter` -> `UseAuthorization` -> Endpoints (`MapOpenApi` Dev-only + `MapControllers`).
- `GlobalLimiter` (`general-api`: 120 / 60s) partitions authenticated requests by verified `sub` (`user:{guid}`) and anonymous requests by `RemoteIpAddress` (`ip:{addr}`).
- `login` policy (10 / 60s per IP) stacks on `POST /api/v1/auth/login` without replacing global rate limiting. Because `MosnadFood.Web` runs as Blazor Interactive Server, all employee logins originating from the web server share its client IP unless a trusted reverse proxy (`ForwardedHeadersOptions` with explicit `KnownProxies`/`KnownNetworks`) forwards originating client IPs; Identity per-account lockout remains the primary credential-stuffing control per user.

## 10. Initial Administrator CLI Bootstrap
No HTTP bootstrap endpoint or automatic startup admin creation exists. Initial creation uses an explicit CLI command protected by SQL Server `sp_getapplock` (`Exclusive`, `Transaction`) inside a `Serializable` transaction, assigning `Admin` + `Employee` with `IsActive = true`, `MustChangePassword = true`, and recording `InitialAdministratorCreated`. Plaintext CLI `--password` arguments are rejected.

Manual command for future approved execution against `MasnadFood_Dev`:
```powershell
$env:MASNADFOOD_BOOTSTRAP_ADMIN_PASSWORD = Read-Host -MaskInput "Enter temporary admin password"
dotnet run --project "MasnadFood.Api/MasnadFood.Api.csproj" -- bootstrap-admin --username "admin" --full-name "System Administrator" --phone "777000000" --gender Male --confirm-database MasnadFood_Dev
Remove-Item Env:MASNADFOOD_BOOTSTRAP_ADMIN_PASSWORD
```
(Or omit the environment variable in an interactive terminal to be prompted securely with masked input.)

## 11. Running Integration Tests & Future Blazor Integration
```powershell
dotnet test "tests/MasnadFood.ApiTests/MasnadFood.ApiTests.csproj" --verbosity normal
```
- Because `MasnadFood.Web` runs interactive circuits on the server (`InteractiveServer`), store short-lived bearer tokens only in protected server session/circuit state, forward `AuthenticationStateProvider`, and enforce `[Authorize]` independently on every API route.

## 12. Security Review Hardening Notes (API-06)
- `OnMessageReceived` caps inbound Bearer header tokens at `4096` characters (`401 AUTH_UNAUTHORIZED`) before cryptographic parsing or DB lookups.
- `JwtOptions` validates key byte length (`>= 32`), uniqueness between `SigningKey` and `TokenVersionFingerprintKey`, and rejects predictable sequential ASCII runs; production keys should always come from CSPRNG generation (`RandomNumberGenerator.GetBytes(32)`).
- `InitialAdminBootstrapService` shares the canonical `MasnadFood:ActiveAdminMembership` lock with `EmployeesService`, and all administrative write transactions revalidate acting administrator state via `IAdminActorValidator`.
