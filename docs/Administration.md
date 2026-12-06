# Mosnad Food — API-06: Administration & Menu Management Guide

## 1. Administrative & Employee-Facing Routes (`20` New Endpoints; `26` Total)
| Controller | Routes | Policy |
| :--- | :--- | :--- |
| `EmployeesController` (`6`) | `GET /api/v1/employees`, `GET /api/v1/employees/{id:guid}`, `POST /api/v1/employees`, `PUT /api/v1/employees/{id:guid}`, `PATCH /api/v1/employees/{id:guid}/status`, `POST /api/v1/employees/{id:guid}/reset-password` | `AdminOnly` |
| `SystemSettingsController` (`2`) | `GET /api/v1/system-settings`, `PUT /api/v1/system-settings` | `AdminOnly` |
| `FoodCategoriesController` (`4`) | `GET /api/v1/food-categories` *(reads)* / `POST`, `PUT /{id:int}`, `PATCH /{id:int}/status` *(writes)* | `AuthenticatedActiveUser` / `AdminOnly` |
| `FoodItemsController` (`8`) | `GET /api/v1/food-items`, `GET /menu`, `GET /{id:int}` *(reads)* / `POST`, `PUT /{id:int}`, `PATCH /{id:int}/price`, `PATCH /{id:int}/availability`, `POST /{id:int}/archive` *(writes)* | `AuthenticatedActiveUser` / `AdminOnly` |

## 2. Employee Lifecycle, Account Revocation & Historical Preservation
- **Creation:** Executed atomically with `UserManager<ApplicationUser>` (`IsActive = true`, `MustChangePassword = true`). `Admin` accounts receive both `Admin` and `Employee` roles so administrators retain personal meal-ordering eligibility (`ActiveEmployee`). Uniqueness of usernames relies on Identity + SQL Server `UserNameIndex`; phone numbers and emails have no invented unique constraints.
- **Updates & Role Changes:** Managed via `UpdateEmployeeRequestDto` and Identity `ConcurrencyStamp` (`409 CONCURRENCY_CONFLICT` on mismatch). Password hashes are never modified by general updates. Changing roles or usernames rotates `SecurityStamp`, revoking prior JWTs (`401 AUTH_TOKEN_REVOKED`).
- **Soft Deactivation (`IsActive`):** Never deletes `AspNetUsers` rows (`AppendOnlySaveChangesInterceptor` blocks physical deletes). Deactivating rotates `SecurityStamp` and blocks active/new requests with `403 AUTH_ACCOUNT_DISABLED` while preserving all orders, participants, approvals, payments, and audit logs. Reactivating preserves historical data.
- **Password Reset:** Uses `UserManager.GeneratePasswordResetTokenAsync` + `ResetPasswordAsync` (token never logged or returned), sets `MustChangePassword = true`, rotates `SecurityStamp` atomically, and blocks self-reset (`409 SELF_PASSWORD_RESET_FORBIDDEN`) to prevent accidental administrator self-lockout; administrators use `POST /api/v1/auth/change-password`.

## 3. Last Active Administrator Protection & Actor Revalidation
- All operations affecting active administrator counts acquire the exclusive transaction-scoped SQL Server application lock `MasnadFood:ActiveAdminMembership` via [AppLockHelper.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Infrastructure/Persistence/AppLockHelper.cs) — coordinated with `InitialAdminBootstrapService`.
- Every administrative write transaction revalidates the acting caller (`IAdminActorValidator`) inside the transaction (`Exists`, `IsActive`, `!MustChangePassword`, `Admin` role) to prevent TOCTOU races from stale JWTs.
- Deactivating or demoting the last active administrator fails with `409 LAST_ADMIN_PROTECTION`. Self-deactivation fails with `409 SELF_DEACTIVATION_FORBIDDEN` as a documented technical safeguard.

## 4. Same-Day Employee Eligibility (`AD-06`) & Scheduler Coordination
- Implemented in [SameDayEligibilityService.cs](file:///c:/Users/nazee/Documents/GitHub/Masnad%20Food/MasnadFood.Api/Features/Employees/SameDayEligibilityService.cs) using `Asia/Aden` (`CompanyTimeZoneHelper` + `TimeProvider`).
- When creating or reactivating an active account, the service acquires `MasnadFood:DailySession:{yyyy-MM-dd}` after `MasnadFood:ActiveAdminMembership`, inspects today's `DailySession`, and creates a `DailyParticipant` **only** if `Status == DailySessionStatus.Open` and `OpeningTime <= localTime < ClosingTime`. If already closed (even with stale `Open` status past `10:50:00`) or before opening, no participant is added and no session is created.
- **Future Scheduler Contract (API-07):** Automatic session opening and closing jobs must acquire `MasnadFood:DailySession:{yyyy-MM-dd}` and `MasnadFood:SystemSettings` before snapshotting `SystemSetting Id = 1` or inserting initial `DailyParticipants`, guaranteeing no active employee created during session opening is missed and no late activation joins a closed session.

## 5. System Settings Snapshots (`Id = 1`)
- Strictly enforces the single pre-seeded record (`Id = 1`). Missing record returns `404 RESOURCE_NOT_FOUND` without silent recreation.
- `TimeZoneId` (`Asia/Aden`) and `CurrencyCode` (`YER`) are immutable. `DailyBudget > 0`, `AllowedBudgetExcess` (`null` distinct from `0`), arithmetic sum bounds for `decimal(18,2)`, `OpeningTime < ClosingTime` (`time(0)`), and `RowVersion` (`409 CONCURRENCY_CONFLICT`) are validated. Updates never alter historical `DailySession` snapshots.

## 6. Menu Visibility, Pricing, Availability & Archiving (`AD-05`)
- **Service-Level Name Uniqueness:** SQL Server has no unique indexes on `FoodCategories.Name` or `FoodItems(FoodCategoryId, Name)`. Both `FoodCategoriesService` and `FoodItemsService` enforce normalized whitespace/case-insensitive uniqueness transactionally under `MasnadFood:MenuCatalog` (`sp_getapplock`).
- **Effective Visibility:** Employees see an item only when `Category.IsActive && !Item.IsArchived && Item.IsAvailable`. `GET /api/v1/food-items`, `GET /api/v1/food-items/menu`, and `GET /api/v1/food-items/{id}` enforce this server-side regardless of query flags (`404` on direct access for hidden items).
- **AD-05 Separation & Snapshots:** `PUT` edits `FoodCategoryId`, `Name`, and `Unit` only. Dedicated endpoints handle price, availability, and archiving. Archiving sets `IsArchived = true, IsAvailable = false` permanently (`409 FOOD_ITEM_ARCHIVED` / `409 FOOD_ITEM_ALREADY_ARCHIVED`). Historical `OrderItem` snapshots are never mutated. Future `API-07` order submissions must acquire `Shared` (or `Exclusive` per policy) `MasnadFood:MenuCatalog` locks after `MasnadFood:DailySession:{date}` when validating live prices.

## 7. Transaction & Lock Ordering & Shared Auditing
Canonical transaction lock order prevents deadlocks across all modules:
`ActiveAdminMembership` -> `SystemSettings` -> `DailySession:{date}` -> `MenuCatalog`.
Note: Application locks serialize cooperative application writers inside this solution and do not block arbitrary external SQL clients. All 13 administrative actions plus 4 authentication actions emit allowlisted `AuditLog` entries via shared `IAuditWriter` inside the mutating database transaction (`409` error codes listed in `ApiErrorCodes.cs`).

## 8. Running Tests
```powershell
dotnet test "tests/MasnadFood.ApiTests/MasnadFood.ApiTests.csproj" --verbosity normal
```
All mutating integration tests run strictly against `MasnadFood_Test` with explicit server/database/migration guards and targeted cleanup.
