# Mosnad Food — Complete Frontend Route & Screen Inventory (FE-01)

Every planned Blazor route maps directly to verified `MasnadFood.Api` endpoints and `MasnadFood.Core` contracts without inventing unbacked capabilities.

---

## 1. Authentication & Shell Entry (`/`, `/auth/*`)

| Route | Title (Arabic) | Access Policy | Purpose | Primary Backend Endpoints & DTOs |
| :--- | :--- | :--- | :--- | :--- |
| `/` | البوابة الرئيسية | Public / Redirector | Routes authenticated users to `/auth/change-password` (`MustChangePassword`), `/admin/dashboard` (`Admin`), or `/employee/today` (`Employee`); otherwise `/auth/login`. | `GET /api/v1/auth/me` (`CurrentUserDto`) |
| `/auth/login` | تسجيل الدخول | Anonymous | Username + password sign-in, displays account lock (`423`), disabled (`403`), or rate-limit (`429`) Arabic guidance. | `POST /api/v1/auth/login` (`LoginRequestDto` → `LoginResponseDto`) |
| `/auth/change-password` | تغيير كلمة المرور | `AllowPasswordChange` | Mandatory first-login password update or voluntary rotation; forces re-auth/redirect after success. | `POST /api/v1/auth/change-password` (`ChangePasswordRequestDto`), `POST /api/v1/auth/logout` |

---

## 2. Employee Portal (`/employee/*` — `Employee` and `Admin`)

| Route | Title (Arabic) | Purpose | Primary Backend Endpoints & DTOs |
| :--- | :--- | :--- | :--- |
| `/employee/today` | غداء اليوم | Live daily session status (`SessionOperationalStatus`), cutoff countdown, active menu catalog grouped by category, live cart synced to `BasicBudget` / `AllowedBudgetExcess`, draft save, submit, revise rejected/submitted order (`ExpectedUnitPrice` + `RowVersion`), or cancel. Handles `MENU_PRICE_CHANGED` & `CONCURRENCY_CONFLICT`. | `GET /api/v1/daily-sessions/current` (`CurrentDailySessionDto`), `GET /api/v1/menu` (`ActiveMenuResponseDto`), `GET /api/v1/orders/my/today` (`MyTodayOrderDto`), `PUT /api/v1/orders/my/today` (`UpsertMyTodayOrderRequestDto`), `POST /api/v1/orders/my/today/submit` (`SubmitMyTodayOrderRequestDto`), `POST /api/v1/orders/my/today/revise-and-submit` (`ReviseAndSubmitMyOrderRequestDto`), `POST /api/v1/orders/my/today/cancel` (`ConcurrencyCommandDto`) |
| `/employee/orders` | طلباتي السابقة | Paginated employee order history filtered by date range & `OrderStatus`, showing `OrderTotal`, `CompanyShare`, `EmployeeShare`, `ExcessPaymentStatus`, and link to full order detail drawer. | `GET /api/v1/orders/my` (`MyOrdersQueryDto` → `PagedResponseDto<OrderSummaryDto>`) |
| `/employee/orders/{orderId:int}` | تفاصيل الطلب | Full line-item snapshot, server-authoritative financial breakdown, approval/rejection history notes, and payment ledger summary for a specific owned order. | `GET /api/v1/orders/{orderId}` (`OrderDetailDto`), `GET /api/v1/orders/{orderId}/payments` (`IReadOnlyList<OrderPaymentSummaryDto>`) |
| `/employee/account` | حسابي | Profile summary (`CurrentUserDto`) + voluntary password change link + safe sign out. | `GET /api/v1/auth/me` (`CurrentUserDto`), `POST /api/v1/auth/logout` |

---

## 3. Admin Portal (`/admin/*` — `Admin` Only)

| Route | Title (Arabic) | Purpose | Primary Backend Endpoints & DTOs |
| :--- | :--- | :--- | :--- |
| `/admin/dashboard` | لوحة التحكم | Operational command center: today's session card (`SessionOperationalStatus`, `Open/Close`), quick links to pending approvals badge, outstanding collections, export readiness, and daily summary KPIs. | `GET /api/v1/daily-sessions/current`, `GET /api/v1/approvals/pending`, `GET /api/v1/reports/daily` (`DailyFinancialReportDto`) |
| `/admin/sessions` | الجلسات اليومية | List & filter daily sessions (`FromDate`, `ToDate`, `Status`), manual `فتح جلسة اليوم` / `فتح جلسة لتاريخ محدد`, `إغلاق الجلسة`, and entry to session cockpit. | `GET /api/v1/daily-sessions` (`PagedResponseDto<DailySessionSummaryDto>`), `POST /api/v1/daily-sessions/open-today`, `POST /api/v1/daily-sessions/open-for-date`, `POST /api/v1/daily-sessions/{id}/close` (`ConcurrencyCommandDto`) |
| `/admin/sessions/{dailySessionId:int}` | تفاصيل الجلسة والتصدير والإتمام | Full session cockpit: financial counters (`TotalMealCost`, `TotalEmployeeExcess`, `TotalCollectedExcess`, `TotalOutstandingExcess`), export preview, **download/generate corporate Arabic PDF**, cash collection shortcut, and **Normal vs Zero-Order completion** (`DeliveryFee`, `ReceiptConfirmed`, `RestaurantSettlementConfirmed`, `RowVersion`). | `GET /api/v1/daily-sessions/{id}` (`DailySessionDetailDto`), `GET /api/v1/daily-sessions/{id}/export-preview` (`DailySessionExportPreviewDto`), `POST /api/v1/daily-sessions/{id}/export-pdf` (`application/pdf`), `GET /api/v1/daily-sessions/{id}/export-pdf/download` (`application/pdf`), `POST /api/v1/daily-sessions/{id}/complete` (`CompleteDailySessionRequestDto`) |
| `/admin/approvals` | طلبات الاعتماد | Pending over-budget queue highlighting `IsSelfApproval`, item breakdown, approve/reject modal (`OrderRevision` + optional `DecisionNote` + `RowVersion`), plus searchable historical approval audit log. | `GET /api/v1/approvals/pending` (`PagedResponseDto<PendingApprovalOrderDto>`), `POST /api/v1/approvals/orders/{orderId}/approve` (`OrderApprovalDecisionRequestDto`), `POST /api/v1/approvals/orders/{orderId}/reject`, `GET /api/v1/approvals/history` (`PagedResponseDto<OrderApprovalHistoryDto>`) |
| `/admin/orders` | جميع الطلبات | Cross-session admin order browser filtered by `DailySessionId`, `BusinessDate`, `Status`, `UserId`, `RequiresApprovalOnly`, `ExcessPaymentStatus`. | `GET /api/v1/orders` (`AdminOrdersQueryDto` → `PagedResponseDto<OrderSummaryDto>`), `GET /api/v1/orders/{orderId}` (`OrderDetailDto`) |
| `/admin/collections` | التحصيل النقدي والمدفوعات | Session-scoped cash collection workbench (`PaymentStatus` filter), one-click excess collection (`OperationId` + `ExpectedOrderRevision` + `OrderRowVersion`), payment reversal with mandatory reason (`OperationId`), and global ledger history. | `GET /api/v1/daily-sessions/{id}/collections` (`DailySessionCollectionsDto`), `POST /api/v1/orders/{orderId}/payments/collect` (`CollectOrderExcessRequestDto`), `POST /api/v1/order-payments/{paymentId}/reverse` (`ReverseOrderPaymentRequestDto`), `GET /api/v1/order-payments` (`PagedResponseDto<OrderPaymentLedgerItemDto>`) |
| `/admin/menu` | إدارة القائمة | Two-tab or split workspace: Food Categories (create/rename/activate/deactivate) + Food Items (search/filter/include archived, create, update, price update with `RowVersion`, availability toggle, archive with `RowVersion`). | `GET/POST/PUT /api/v1/food-categories*`, `PATCH /api/v1/food-categories/{id}/status`, `GET/POST/PUT /api/v1/food-items*`, `PATCH /api/v1/food-items/{id}/price`, `PATCH /api/v1/food-items/{id}/availability`, `POST /api/v1/food-items/{id}/archive` |
| `/admin/employees` | إدارة الموظفين | Directory (`Search`, `IsActive`, `Role`, `MustChangePassword`), create employee + temporary password, edit profile/role, activate/deactivate (noting same-day eligibility rule), and reset temporary password (disabled for self). | `GET/POST /api/v1/employees`, `GET/PUT /api/v1/employees/{id}`, `PATCH /api/v1/employees/{id}/status`, `POST /api/v1/employees/{id}/reset-password` |
| `/admin/reports` | التقارير المالية | Daily report (`FinancialCompletenessStatus`), date-range period financial report (`KnownDeliveryFees`, `SessionsWithUnknownDeliveryFeeCount`, `PeriodDailyBreakdownDto`), and employee participation report (`HasOutstandingExcessOnly`). | `GET /api/v1/reports/daily`, `GET /api/v1/reports/period`, `GET /api/v1/reports/employees` |
| `/admin/audit-logs` | سجل التدقيق | Filterable security & operational audit trail (`FromUtc`, `ToUtc`, `ActorUserId`, `ActorType`, `Action`, `EntityType`, `EntityId`) with safe JSON diff inspector (`OldValuesJson` / `NewValuesJson`). | `GET /api/v1/audit-logs` (`PagedResponseDto<AuditLogDto>`) |
| `/admin/settings` | إعدادات النظام | View and update `CompanyName`, `RestaurantName`, `RestaurantPhone`, `DailyBudget`, `AllowedBudgetExcess`, `OpeningTime`, `ClosingTime`, preserving `RowVersion` (`TimeZoneId = Asia/Aden` & `CurrencyCode = YER` read-only). | `GET /api/v1/system-settings` (`SystemSettingDto`), `PUT /api/v1/system-settings` (`UpdateSystemSettingRequestDto`) |
