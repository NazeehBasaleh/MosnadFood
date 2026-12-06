# Mosnad Food — Production Deployment & Operations Guide

## 1. Runtime & Environment Requirements

- **.NET Runtime:** .NET 10 ASP.NET Core Runtime (`net10.0`).
- **Database Engine:** SQL Server 2019+ / Azure SQL supporting UTF-8, `datetime2`, `date`, `time(0)`, `rowversion`, and `sp_getapplock`.
- **Native PDF Assets:** `SkiaSharp` (`4.159.0`), `SkiaSharp.HarfBuzz` (`4.159.0`), `Topten.RichTextKit` (`0.7.177`), and embedded `Readex Pro` fonts + official logo bundled directly inside `MasnadFood.Api` (no external Chromium/Puppeteer binary or OS font installation required on Windows or Linux with native SkiaSharp assets).

---

## 2. Production Secrets & Configuration Checklist

Never commit real secrets into `appsettings.json`. Supply strictly via Environment Variables, Key Vault, or User Secrets (Development only):

```powershell
# Required Production Environment Variables (illustrative placeholders only)
ConnectionStrings__DefaultConnection="Server=<HOST>;Database=<DB>;User Id=<RUNTIME_USER>;Password=<STRONG_ROTATED_SECRET>;Encrypt=True;TrustServerCertificate=False;MultipleActiveResultSets=True;"
Jwt__Issuer="https://api.example.com"
Jwt__Audience="https://web.example.com"
Jwt__SigningKey="<64+ random byte secret distinct from fingerprint key>"
Jwt__TokenVersionFingerprintKey="<64+ random byte secret distinct from signing key>"
ASPNETCORE_ENVIRONMENT="Production"
```

- Startup validates `JwtOptions`, `ApiOptions`, `RequestLimitsOptions`, `ApiRateLimitingOptions`, `HealthOptions`, and `DailySessionSchedulerOptions` via `ValidateDataAnnotations().ValidateOnStart()`. Missing/weak JWT secrets or empty `ConnectionStrings:DefaultConnection` fail fast at startup.
- **Reverse Proxies:** Only enable `UseForwardedHeaders()` with explicit `KnownProxies` / `KnownNetworks` if terminating TLS behind Nginx/IIS ARR/YARP so per-IP rate limiting preserves genuine client IPs.

---

## 3. SQL Server Principal Separation & Append-Only Hardening (`Section 14`)

Separate **schema migration** privileges from **runtime API** privileges (`never grant db_owner to the runtime API login`):

```sql
-- Example Production SQL Hardening Script (Review & execute with DBA privileges)
-- 1. Create dedicated logins/users: [mosnad_migrator] (CI/CD only) and [mosnad_api_runtime] (runtime)

CREATE USER [mosnad_api_runtime] FOR LOGIN [mosnad_api_runtime];

ALTER ROLE [db_datareader] ADD MEMBER [mosnad_api_runtime];
ALTER ROLE [db_datawriter] ADD MEMBER [mosnad_api_runtime];

-- 2. Enforce append-only database permissions beyond EF Core AppendOnlySaveChangesInterceptor
DENY UPDATE, DELETE ON [dbo].[OrderApprovals] TO [mosnad_api_runtime];
DENY UPDATE, DELETE ON [dbo].[OrderPayments]  TO [mosnad_api_runtime];
DENY UPDATE, DELETE ON [dbo].[AuditLogs]      TO [mosnad_api_runtime];

-- 3. Prohibit physical user deletion at DB permission level (soft deactivate via IsActive = 0)
DENY DELETE ON [dbo].[AspNetUsers] TO [mosnad_api_runtime];
```

> **Remaining DBA Risk:** Sysadmin / `db_owner` principals and direct raw SQL sessions retain physical bypass capabilities; database backups, audit retention, and separation of duties protect against privileged misuse.

---

## 4. Migration, Bootstrap & Rollback Procedure

1. **Before Starting Updated API:** Backup SQL Server database, then run approved migrations using the migrator principal:
   ```powershell
   dotnet ef database update --project MasnadFood.EF/MasnadFood.EF.csproj --startup-project MasnadFood.EF/MasnadFood.EF.csproj --connection "<MIGRATOR_CONN>"
   ```
2. **Database Seeding & Initial Admin Bootstrap:** Start API or run bootstrap CLI (`--confirm-database <ExactDbName>`) against the target DB once to seed roles/settings and create the initial Admin (`MustChangePassword = true`).
   - Note: Remote check against `db85388` confirmed `3` applied migrations (`APPLIED=3`) and **`0` seeded roles/settings/users (`ROLES=0, SETTINGS=0, USERS=0`)** — initial seeding and admin bootstrap must run before live usage.
3. **Rollback:** Restore pre-deployment database backup if a destructive migration rollback were ever introduced (`MasnadFood` current 3 migrations represent additive V1 baseline).

---

## 5. Continuous Process Hosting for `DailySessionScheduler`

`DailySessionScheduler` runs **only while the API process is alive**. Idle/sleeping worker pools pause ticks until restart reconciliation wakes (`ReconcileStartupAsync` closes overdue open sessions without fabricating missed dates):

- **Windows Service / Linux `systemd` / Dedicated Docker Container (Recommended):** Run continuously with restart-on-failure.
- **IIS (Windows):** Set Application Pool `.NET CLR Version = No Managed Code`, **`Start Mode = AlwaysRunning`**, **`Idle Time-out = 0`**, install **IIS Application Initialization** (`preloadEnabled = true`), and verify `/api/v1/health/live` warms cleanly without triggering premature container restarts via `/ready` during brief SQL hiccups.
- **Shared Auto-Sleep Hosting:** Inadequate for guaranteed `08:00` opening and `10:50` closing without external keep-alive or moving to dedicated hosting.
