# Mosnad Lunch Ordering App (`MasnadFood`) — Claude Code Guide

Internal employee lunch-ordering platform for **Mosnad (مسند)**. Primary UI language is **Arabic (RTL)**.

## Solution Structure & Stack (.NET 10)

- `MasnadFood.Core` — Domain entities, enums, DTOs, contracts, and shared validation (zero EF Core or Web API dependencies).
- `MasnadFood.EF` — `DbContext`, SQL Server entity configurations, indexes, concurrency tokens, and EF Core migrations.
- `MasnadFood.Api` — ASP.NET Core REST API (`net10.0`), JWT Bearer authentication, authorization policies, `ProblemDetails`, and OpenAPI.
- `MosnadFood.Web` — **Blazor Web App with `InteractiveServer`** (`@rendermode InteractiveServer`, Bootstrap 5 RTL, CSS custom properties, CSS isolation). **Do NOT use Blazor WebAssembly patterns.**

## Domain Invariants

1. **Daily Order Window & Cutoff:** Orders open automatically each workday and close strictly at **10:50:00 AM in the company timezone** (`TimeProvider` + `TimeZoneInfo`, never `DateTime.Now`).
2. **Employee Budget & Delivery Fee:** Each employee has a meal budget. **The company pays delivery fees outside the employee's budget** — never deduct delivery fees from employee budget limits.
3. **Admin Self-Order Only (No Proxy Ordering):** Admins can manage menus/vendors and place **their own personal lunch order**, but **must never order on behalf of another employee**. Order ownership always comes from validated JWT claims on the server.
4. **Concurrency & Idempotency:** Guard against double-click submissions in Blazor and race conditions/concurrent orders in SQL Server + EF Core.

## Installed Project Skills (`.claude/skills/`)

Load only the skills relevant to the current task:

| Area | Skills |
| :--- | :--- |
| **Product & UX Flows** | `journey-mapping`, `ux-heuristics-review`, `mosnad-lunch-rules` |
| **Arabic RTL UI & Accessibility** | `mosnad-ui-rtl`, `web-design-guidelines` |
| **Figma & Design Tokens** | `figma-design-to-code`, `figma-use`, `mosnad-ui-rtl` |
| **Blazor Interactive Server** | `blazor`, `author-component`, `collect-user-input`, `fetch-and-send-data` |
| **ASP.NET Core REST API** | `dotnet-webapi`, `aspnet-core`, `architecture` |
| **EF Core & SQL Server** | `entity-framework-core`, `architecture`, `mosnad-lunch-rules` |
| **Auth, Ownership & Secrets** | `configure-auth`, `mosnad-security` |
| **Testing & QA** | `mosnad-testing` |
| **Code & Domain Review** | `mosnad-lunch-rules`, `architecture`, `aspnet-core`, `mosnad-security` |
