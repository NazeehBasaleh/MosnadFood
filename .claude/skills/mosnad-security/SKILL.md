---
name: mosnad-security
description: >
  Authentication, JWT validation, authorization policies, order-ownership enforcement,
  secrets protection, and safe logging rules for MasnadFood.Api and MosnadFood.Web.
  USE WHEN configuring JWT/auth, reviewing [Authorize] policies, enforcing order ownership
  or admin boundaries, handling secrets, or auditing API/UI security and logs.
---

# Mosnad Security & Authorization

Security standards for **Masnad** (`MasnadFood.Api` + `MosnadFood.Web` Interactive Server + `MasnadFood.EF`).

## Core Security Invariants

1. **Server-Authoritative Identity & Ownership (No Proxy Ordering):**
   - Extract the acting employee's identity exclusively from validated JWT claims (`ClaimTypes.NameIdentifier` / `sub`) on the server.
   - **Never** accept `EmployeeId`, `UserId`, or `OnBehalfOfUserId` from request payloads or query parameters on lunch-ordering endpoints.
   - **Admin Boundary:** Admins (`Admin` role) can access menu/vendor/report administration endpoints AND can place orders **for themselves only** using their own authenticated identity. Block any endpoint or UI flow attempting to order on behalf of another employee (`403 Forbidden`).

2. **Server-Authoritative Cutoff & Budget Checks:**
   - Never trust client-submitted totals, budgets, delivery fees, or timestamps.
   - Recompute meal totals from authoritative database prices, check `availableBudget` against meal total (excluding company-paid delivery fee), and check `TimeProvider` against the `10:50:00` company-timezone cutoff inside the API/domain service.

3. **JWT & Secrets Management:**
   - Never hardcode JWT signing keys, SQL Server connection strings, or API keys in source code or committed `appsettings.json`.
   - Use User Secrets in local development and environment variables (`Jwt__Key`, `ConnectionStrings__DefaultConnection`) in deployment; fail fast at startup if signing key is missing or shorter than 256 bits.
   - Validate `Issuer`, `Audience`, `Lifetime`, and `IssuerSigningKey` strictly (`ClockSkew` kept tight).

4. **Blazor Interactive Server Auth Discipline:**
   - Treat `<AuthorizeView>` and UI visibility checks as UX only; every API endpoint and server action must enforce `[Authorize]` / policy checks independently.
   - Guard against open redirects on `returnUrl` using local-URL validation (`Uri.IsWellFormedUriString(..., UriKind.Relative)` / `LocalRedirect`).

5. **Safe Error Responses & Logging:**
   - Mask internal exceptions and stack traces via `ProblemDetails` in non-development environments.
   - **Never** log JWTs, passwords, connection strings, or sensitive employee personal/financial details in structured logs.
