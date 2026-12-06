# Mosnad Food — Complete REST API Endpoint Reference (53 Endpoints)

All protected routes default to strict `camelCase` JSON (`JsonNumberHandling.Strict`, string-only enums, ISO `DateOnly` `yyyy-MM-dd`, `TimeOnly` `HH:mm:ss`, UTC `DateTimeOffset`, 8-byte Base64 `RowVersion`). Failures return RFC 7807 `ApiProblemDetails` (`application/problem+json`) containing `errorCode` and `traceId`.

---

## 1. Health (`HealthController` — 2 Endpoints)

| Method | Route | Policy | Request | Response (`200`) | Common Errors |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/health/live` | `AllowAnonymous` | — | `HealthStatusDto` | `429` |
| `GET` | `/api/v1/health/ready` | `AllowAnonymous` | — | `HealthStatusDto` | `429`, `503` |

## 2. Auth (`AuthController` — 4 Endpoints)

| Method | Route | Policy | Request | Response | Common Errors |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `POST` | `/api/v1/auth/login` | `AllowAnonymous` (`login` limiter) | `LoginRequestDto` | `200 LoginResponseDto` | `400`, `401`, `403`, `423`, `429`, `503` |
| `POST` | `/api/v1/auth/change-password` | `AllowPasswordChange` | `ChangePasswordRequestDto` | `200 LoginResponseDto` | `400`, `401`, `403`, `429`, `503` |
| `POST` | `/api/v1/auth/logout` | `AllowPasswordChange` | — | `204 NoContent` | `401`, `403`, `429`, `503` |
| `GET` | `/api/v1/auth/me` | `AllowPasswordChange` | — | `200 CurrentUserDto` | `401`, `403`, `429`, `503` |

## 3. Employees (`EmployeesController` — 6 Endpoints)

| Method | Route | Policy | Request / Query | Response | Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/employees` | `AdminOnly` | `EmployeesQueryDto` (Paged `1..100`) | `200 PagedResponseDto<EmployeeSummaryDto>` | Search/role/status/sort |
| `GET` | `/api/v1/employees/{id:guid}` | `AdminOnly` | `id` | `200 EmployeeDetailDto` | `404` if missing |
| `POST` | `/api/v1/employees` | `AdminOnly` | `CreateEmployeeRequestDto` | `201 EmployeeDetailDto` | Forces `MustChangePassword`; `AD-06` eligibility |
| `PUT` | `/api/v1/employees/{id:guid}` | `AdminOnly` | `UpdateEmployeeRequestDto` | `200 EmployeeDetailDto` | Protects last active admin (`409 LAST_ADMIN_PROTECTION`) |
| `PATCH` | `/api/v1/employees/{id:guid}/status` | `AdminOnly` | `SetEmployeeStatusRequestDto` | `200 EmployeeDetailDto` | Revokes tokens on deactivate; `AD-06` on reactivate |
| `POST` | `/api/v1/employees/{id:guid}/reset-password` | `AdminOnly` | `ResetEmployeePasswordRequestDto` | `204 NoContent` | Self-reset forbidden (`403`) |

## 4. System Settings (`SystemSettingsController` — 2 Endpoints)

| Method | Route | Policy | Request | Response | Concurrency |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/system-settings` | `AdminOnly` | — | `200 SystemSettingDto` | Includes `RowVersion`, `IsConfigured` |
| `PUT` | `/api/v1/system-settings` | `AdminOnly` | `UpdateSystemSettingRequestDto` | `200 SystemSettingDto` | Requires `RowVersion` (`409 CONCURRENCY_CONFLICT`) |

## 5. Food Categories (`FoodCategoriesController` — 4 Endpoints)

| Method | Route | Policy | Request / Query | Response | Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/food-categories` | `AuthenticatedActiveUser` | `includeInactive` (`bool`) | `200 IReadOnlyList<FoodCategoryDto>` | Non-admins see active only |
| `POST` | `/api/v1/food-categories` | `AdminOnly` | `CreateFoodCategoryRequestDto` | `201 FoodCategoryDto` | `409 CATEGORY_NAME_EXISTS` |
| `PUT` | `/api/v1/food-categories/{id:int}` | `AdminOnly` | `UpdateFoodCategoryRequestDto` | `200 FoodCategoryDto` | `404`, `409` |
| `PATCH` | `/api/v1/food-categories/{id:int}/status` | `AdminOnly` | `SetFoodCategoryStatusRequestDto` | `200 FoodCategoryDto` | Soft active toggle |

## 6. Food Items (`FoodItemsController` — 8 Endpoints)

| Method | Route | Policy | Request / Query | Response | Concurrency / Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/food-items` | `AuthenticatedActiveUser` | `FoodItemsQueryDto` (Paged) | `200 PagedResponseDto<FoodItemDto>` | Scoped by role |
| `GET` | `/api/v1/food-items/menu` | `AuthenticatedActiveUser` | — | `200 ActiveMenuResponseDto` | Active categories & available non-archived items |
| `GET` | `/api/v1/food-items/{id:int}` | `AuthenticatedActiveUser` | `id` | `200 FoodItemDto` | Hidden from non-admins if unavailable/archived |
| `POST` | `/api/v1/food-items` | `AdminOnly` | `CreateFoodItemRequestDto` | `201 FoodItemDto` | `409 FOOD_ITEM_NAME_EXISTS` |
| `PUT` | `/api/v1/food-items/{id:int}` | `AdminOnly` | `UpdateFoodItemRequestDto` | `200 FoodItemDto` | Requires `RowVersion`; rejected if archived |
| `PATCH` | `/api/v1/food-items/{id:int}/price` | `AdminOnly` | `UpdateFoodItemPriceRequestDto` | `200 FoodItemDto` | Requires `RowVersion`; leaves snapshots intact |
| `PATCH` | `/api/v1/food-items/{id:int}/availability` | `AdminOnly` | `SetFoodItemAvailabilityRequestDto` | `200 FoodItemDto` | Requires `RowVersion` |
| `POST` | `/api/v1/food-items/{id:int}/archive` | `AdminOnly` | `ConcurrencyCommandDto` | `200 FoodItemDto` | Requires `RowVersion`; permanent archive (`AD-05`) |

## 7. Daily Sessions (`DailySessionsController` — 8 Endpoints)

| Method | Route | Policy | Request / Query | Response | Concurrency / Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/daily-sessions/current` | `AuthenticatedActiveUser` | — | `200 CurrentDailySessionDto` | Authoritative `Asia/Aden` status |
| `GET` | `/api/v1/daily-sessions` | `AdminOnly` | `DailySessionsQueryDto` (Paged) | `200 PagedResponseDto<DailySessionSummaryDto>` | Date/status filter |
| `GET` | `/api/v1/daily-sessions/{id:int}` | `AdminOnly` | `id` | `200 DailySessionDetailDto` | `404`, `409` |
| `GET` | `/api/v1/daily-sessions/{id:int}/collections` | `AdminOnly` | `DailySessionCollectionsQueryDto` (Paged) | `200 DailySessionCollectionsDto` | Excess payment breakdown |
| `GET` | `/api/v1/daily-sessions/{id:int}/export/preview` | `AdminOnly` | `id` | `200 DailySessionExportPreviewDto` | Export readiness & items |
| `POST` | `/api/v1/daily-sessions/{id:int}/export` | `AdminOnly` | `ConcurrencyCommandDto` | `200 application/pdf` | Requires `RowVersion`; `Closed -> Exported` |
| `GET` | `/api/v1/daily-sessions/{id:int}/export/pdf` | `AdminOnly` | `id` | `200 application/pdf` | Historical download (`Exported` / normal `Completed`) |
| `POST` | `/api/v1/daily-sessions/{id:int}/complete` | `AdminOnly` | `CompleteDailySessionRequestDto` | `200 DailySessionDetailDto` | Requires `RowVersion`; `Normal` (`AD-10`) or `ZeroOrder` (`AD-07`) |

## 8. Orders (`OrdersController` — 9 Endpoints)

| Method | Route | Policy | Request / Query | Response | Concurrency / Idempotency |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/orders/my-today` | `ActiveEmployee` | — | `200 MyTodayOrderDto` | Server `sub` claim only |
| `PUT` | `/api/v1/orders/my-today` | `ActiveEmployee` | `UpsertMyTodayOrderRequestDto` | `200 OrderDetailDto` | Optional `RowVersion` for updates; `409 MENU_PRICE_CHANGED` |
| `POST` | `/api/v1/orders/my-today/submit` | `ActiveEmployee` | `SubmitMyTodayOrderRequestDto` | `200 OrderDetailDto` | Requires `RowVersion`; checks `< ClosingTime` |
| `POST` | `/api/v1/orders/my-today/revise` | `ActiveEmployee` | `ReviseAndSubmitMyOrderRequestDto` | `200 OrderDetailDto` | Requires `RowVersion`; increments `OrderRevision` (`AD-04`) |
| `POST` | `/api/v1/orders/my-today/cancel` | `ActiveEmployee` | `ConcurrencyCommandDto` | `200 OrderDetailDto` | Requires `RowVersion` |
| `GET` | `/api/v1/orders/my-history` | `ActiveEmployee` | `MyOrdersQueryDto` (Paged) | `200 PagedResponseDto<OrderSummaryDto>` | Caller's orders only |
| `GET` | `/api/v1/orders/{id:int}` | `ActiveEmployee` | `id` | `200 OrderDetailDto` | Owner or Admin only (`403 AUTH_RESOURCE_FORBIDDEN`) |
| `GET` | `/api/v1/orders` | `AdminOnly` | `AdminOrdersQueryDto` (Paged) | `200 PagedResponseDto<OrderSummaryDto>` | Admin read query |
| `POST` | `/api/v1/orders/{id:int}/collection` | `AdminOnly` | `CollectOrderExcessRequestDto` | `200 OrderPaymentOperationResultDto` | Requires `OperationId` + `ExpectedOrderRevision` + `OrderRowVersion` |

## 9. Approvals (`ApprovalsController` — 4 Endpoints)

| Method | Route | Policy | Request / Query | Response | Concurrency |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/approvals/pending` | `AdminOnly` | `PendingApprovalsQueryDto` (Paged) | `200 PagedResponseDto<PendingApprovalOrderDto>` | `IsSelfOrder` indicator |
| `POST` | `/api/v1/approvals/{orderId:int}/approve` | `AdminOnly` | `OrderApprovalDecisionRequestDto` | `200 OrderDetailDto` | Requires `ExpectedOrderRevision` + `OrderRowVersion` |
| `POST` | `/api/v1/approvals/{orderId:int}/reject` | `AdminOnly` | `OrderApprovalDecisionRequestDto` | `200 OrderDetailDto` | Requires `ExpectedOrderRevision` + `OrderRowVersion` |
| `GET` | `/api/v1/approvals/history` | `AdminOnly` | `ApprovalHistoryQueryDto` (Paged) | `200 PagedResponseDto<OrderApprovalHistoryDto>` | Historical decisions |

## 10. Order Payments (`OrderPaymentsController` — 2 Endpoints)

| Method | Route | Policy | Request / Query | Response | Idempotency |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `POST` | `/api/v1/order-payments/{id:int}/reverse` | `AdminOnly` | `ReverseOrderPaymentRequestDto` | `200 OrderPaymentOperationResultDto` | Requires `OperationId` + non-empty `Reason` (`FIN-12`..`FIN-14`) |
| `GET` | `/api/v1/order-payments` | `AdminOnly` | `OrderPaymentsQueryDto` (Paged) | `200 PagedResponseDto<OrderPaymentLedgerItemDto>` | Append-only ledger history |

## 11. Reports (`ReportsController` — 3 Endpoints)

| Method | Route | Policy | Query | Response | Limits |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/reports/daily-financial` | `AdminOnly` | `businessDate` (`[Required] DateOnly`) | `200 DailyFinancialReportDto` | `Shared` session lock |
| `GET` | `/api/v1/reports/period-financial` | `AdminOnly` | `PeriodFinancialReportQueryDto` | `200 PeriodFinancialReportDto` | Max `366` days; chronological `Shared` locks on uncompleted sessions |
| `GET` | `/api/v1/reports/employee-participation` | `AdminOnly` | `EmployeeParticipationQueryDto` (Paged) | `200 PagedResponseDto<EmployeeParticipationReportItemDto>` | Max `366` days; excludes never-submitted drafts from `CancelledOrdersCount` |

## 12. Audit Logs (`AuditLogsController` — 1 Endpoint)

| Method | Route | Policy | Query | Response | Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `GET` | `/api/v1/audit-logs` | `AdminOnly` | `AuditLogsQueryDto` (Paged) | `200 PagedResponseDto<AuditLogDto>` | `OccurredAtUtc DESC, Id DESC`; read-only `AuditJsonSanitizer` |
