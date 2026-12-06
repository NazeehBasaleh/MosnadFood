# Mosnad Food — Business Rules Traceability Matrix

> **Note:** Superseded rule ("company pays entire approved meal excess above basic budget") was formally superseded prior to V1 implementation by `FIN-01` through `FIN-16`, while preserving all original historical session/order/approval snapshot behavior.

## 1. Core Business & Timezone Rules

| ID | Description | Implementation | Endpoint / Surface | DB Protection | Verified Tests | Status |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `BR-37` | Authoritative `Asia/Aden` company timezone via `TimeProvider` | `CompanyTimeZoneHelper`, `OrderingWindowEvaluator`, `OrdersService`, `DailySessionLifecycleService`, `DailySessionScheduler` | `/daily-sessions/current`, `/orders/*`, scheduler | `time(0)`, `date`, `datetime2` | `OrdersIntegrationTests`, `DailySessionIntegrationTests`, `SchedulerAndHostedIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `BR-53` | Restaurant export requires zero unresolved `PendingApproval` orders; unpaid excess does not block export | `DailySessionExportService`, `SessionTransactionFinancialEvaluator` | `GET .../export/preview`, `POST .../export` | App locks + atomic status checks | `SessionExportAndCompletionIntegrationTests`, `FinalBackendReadinessTests` | Verified |

## 2. Financial Rules (`FIN-01` .. `FIN-16`)

| ID | Description | Implementation | Endpoint | DB Protection | Verified Tests | Status |
| :--- | :--- | :--- | :--- | :--- | :--- | :--- |
| `FIN-01` | Company pays `Min(OrderTotal, BasicBudget)` per confirmed order | `BudgetCalculator`, `OrderFinancialProjection`, `ReportFinancialProjection` | `/orders/*`, `/reports/*` | `CK_DailySessions_BasicBudget_Positive` | `BudgetCalculatorTests`, `ReportsAndAuditUnitTests`, `FinalBackendReadinessTests` | Verified |
| `FIN-02` | Employee pays `Max(0, OrderTotal - BasicBudget)` approved excess | `BudgetCalculator`, `OrderFinancialProjection`, `ApprovalsService` | `/orders/*`, `/approvals/*` | `CK_OrderApprovals_Amounts_NonNegative` | `BudgetCalculatorTests`, `OrderPaymentLedgerTests`, `FinalBackendReadinessTests` | Verified |
| `FIN-03` | Employee pays excess in cash to administrator | `OrderPaymentsService` | `POST /orders/{id}/collection` | `OrderPayments` append-only | `OrderPaymentsIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `FIN-04` | Restaurant invoice equals `TotalCompanyFoodShare + TotalEmployeeExcess` | `DailySessionExportService`, `RestaurantOrderAggregator`, `ReportFinancialProjection` | `/daily-sessions/{id}/export`, `/reports/*` | Snapshots in `OrderItems` & `DailySessions` | `RestaurantExportAndPdfTests`, `ReportsAndAuditIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `FIN-05` | Only administrators record excess collections | `OrderPaymentsController` (`AdminOnly`), `AdminActorValidator` | `POST /orders/{id}/collection` | `ActiveAdminMembership` / `UserSecurity` lock | `OrderPaymentsIntegrationTests` | Verified |
| `FIN-06` | Track payment status, UTC timestamp, and collecting admin ID | `OrderPaymentsService`, `PaymentQueryService` | `/daily-sessions/{id}/collections`, `/order-payments` | `OrderPayments.PerformedByUserId`, `OccurredAtUtc` | `OrderPaymentsIntegrationTests`, `DatabaseTests` (`DB-091`) | Verified |
| `FIN-07` | Full approved excess collected in one transaction (no partial payments) | `OrderPaymentsService`, `OrderPaymentLedgerEvaluator` | `POST /orders/{id}/collection` | Service validation against authoritative `EmployeeShare` | `OrderPaymentLedgerTests`, `OrderPaymentsIntegrationTests` | Verified |
| `FIN-08` | Delivery fee paid wholly by company outside employee budgets (`null != 0`) | `BudgetCalculator`, `DailySessionCompletionService`, `ReportFinancialProjection` | `POST .../complete`, `/reports/*` | `CK_DailySessions_DeliveryFee_NonNegative` | `FinanceAndSessionContractTests`, `SessionExportAndCompletionIntegrationTests`, `ReportsAndAuditUnitTests` | Verified |
| `FIN-09` | Administrators ordering meals follow identical budget, approval, self-approval, and collection rules | `OrdersService`, `ApprovalsService`, `OrderPaymentsService` | `/orders/*`, `/approvals/*` | Same tables/constraints; `IsSelfApproved` tracking | `ApprovalsIntegrationTests`, `OrderPaymentsIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `FIN-10` | Cash collection permitted only after ordering window close and `OrderStatus.Confirmed` | `OrderPaymentsService` | `POST /orders/{id}/collection` | `DailySession` & cutoff lock validation | `OrderPaymentsIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `FIN-11` | Session cannot transition to `Completed` with outstanding employee excess | `DailySessionCompletionService`, `SessionTransactionFinancialEvaluator` | `POST /daily-sessions/{id}/complete` | `DailySession` Exclusive lock + ledger check | `SessionExportAndCompletionIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `FIN-12` | Erroneous collections reversed via append-only compensating transactions + `AuditLog` | `OrderPaymentsService.ReverseOrderPaymentAsync`, `AuditWriter` | `POST /order-payments/{id}/reverse` | `UX_OrderPayments_ReversedPaymentId`, `AppendOnlySaveChangesInterceptor` | `OrderPaymentsIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `FIN-13` | Payment reversal forbidden after `DailySessionStatus.Completed` | `OrderPaymentsService` | `POST /order-payments/{id}/reverse` | Exclusive `DailySession` lock + status check | `OrderPaymentsIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `FIN-14` | Mandatory non-empty reversal reason (`<= 500` chars) | `ReverseOrderPaymentRequestDto`, `RequiredNotBlankAttribute`, `OrderPaymentsService` | `POST /order-payments/{id}/reverse` | `CK_OrderPayments_ReversalIntegrity` | `ValidationAndOrderContractTests`, `OrderPaymentsIntegrationTests`, `DatabaseTests` (`DB-092`) | Verified |
| `FIN-15` | Ledger entity `OrderPayment` -> table `OrderPayments` | `OrderPayment`, `OrderPaymentConfiguration` | All payment endpoints | Schema check verified on `MasnadFood_Test` | `DatabaseTests` (`DB-084`..`DB-092`) | Verified |
| `FIN-16` | Calculated `ExcessPaymentStatus` is `null` for non-confirmed orders | `OrderFinancialProjection`, `SerializationContractTests` | `/orders/*` | N/A (read projection) | `SerializationContractTests`, `OrdersIntegrationTests` | Verified |

## 3. Administrative & Operational Decisions (`AD-01` .. `AD-10`)

| ID | Description | Implementation | Verified Tests | Status |
| :--- | :--- | :--- | :--- | :--- |
| `AD-01` | Admins manage other admins while protecting last active admin | `EmployeesService` (`ActiveAdminMembership` lock) | `AdministrationIntegrationTests` | Verified |
| `AD-02` | Rejection note (`DecisionNote`) optional up to 500 chars | `OrderApprovalDecisionRequestDto`, `ApprovalsService` | `ValidationAndOrderContractTests`, `ApprovalsIntegrationTests` | Verified |
| `AD-03` | Delivery fees immutable after `DailySessionStatus.Completed` | `DailySessionCompletionService` | `SessionExportAndCompletionIntegrationTests` | Verified |
| `AD-04` | Atomic revise-and-submit (`OrderRevision++`, preserves `Order.Id` & approvals) | `OrdersService.ReviseAndSubmitMyTodayAsync` | `OrdersIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `AD-05` | Update / Price / Availability / Archive separated safely on `FoodItems` | `FoodItemsController`, `FoodItemsService` | `AdministrationIntegrationTests` | Verified |
| `AD-06` | Same-day eligibility for accounts created/activated while `Open` before cutoff | `SameDayEligibilityService`, `EmployeesService` | `AdministrationIntegrationTests` | Verified |
| `AD-07` | Zero-order direct completion (`Closed -> Completed`, `DeliveryFee=0`, null export metadata) | `DailySessionCompletionService.CompleteZeroOrder` | `DatabaseTests` (`DB-093`..`DB-102`), `SessionExportAndCompletionIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `AD-08` | Global logout rotates `SecurityStamp` revoking all active tokens | `AuthService.LogoutAsync`, `ActiveUserAuthorizationHandler` | `AuthenticationIntegrationTests`, `FinalBackendReadinessTests` | Verified |
| `AD-09` | Post-export fulfillment issues outside V1 (no post-export order/cancel edits) | `OrdersService` (`Exported`/`Completed` blocked) | `OrdersIntegrationTests`, `SessionExportAndCompletionIntegrationTests` | Verified |
| `AD-10` | Normal completion combines receipt + settlement + full excess check + delivery fee | `DailySessionCompletionService`, `CompleteDailySessionRequestDto` | `SessionExportAndCompletionIntegrationTests`, `FinalBackendReadinessTests` | Verified |
