# مسند فود — جرد مسارات الواجهة FE-01

راجعت المسارات أدناه مقابل Controllers وDTOs الفعلية و[مرجع نقاط API](ApiEndpointReference.md). جميع مسارات API في الجدول نسبية إلى `https://mosnadfoodapi.runasp.net/api/v1/`.

«مدخل أولي» يعني صفحة تعريفية محمية دون بيانات أو وظائف أعمال؛ «مخطط» يعني أنه لا يوجد route component بعد. تفاصيل التصميم والمكونات المشتركة في FE-02، والمصادقة في FE-03.

| مسار الواجهة | التخطيط / السياسة | الحالة | نقاط API والعقود الفعلية للشريحة |
| :--- | :--- | :--- | :--- |
| / | MainLayout / عام | منفّذ: مدخل وروابط بحسب الهوية؛ ليس redirector تلقائيًا | auth/me (CurrentUserDto) عند FE-03 |
| /auth/login | MainLayout / عام | مدخل أولي FE-03 | POST auth/login: LoginRequestDto → LoginResponseDto |
| /auth/change-password | MainLayout / Portal.PasswordChange | مدخل أولي FE-03 | POST auth/change-password: ChangePasswordRequestDto → 200 LoginResponseDto؛ POST auth/logout؛ GET auth/me |
| /auth/access-denied | MainLayout / عام | رسالة وصول منفّذة | لا طلب API |
| /employee و/employee/today | EmployeeLayout / Portal.PersonalOrdering | مدخل أولي FE-04 | GET daily-sessions/current (CurrentDailySessionDto)؛ GET food-items/menu (ActiveMenuResponseDto)؛ GET/PUT orders/my-today (MyTodayOrderDto / UpsertMyTodayOrderRequestDto → OrderDetailDto)؛ POST orders/my-today/submit و/revise و/cancel |
| /employee/orders | EmployeeLayout / Portal.PersonalOrdering | مخطط FE-05 | GET orders/my-history: MyOrdersQueryDto → PagedResponseDto<OrderSummaryDto> |
| /employee/orders/{orderId:int} | EmployeeLayout / Portal.PersonalOrdering | مخطط FE-05 | GET orders/{id}: OrderDetailDto؛ تاريخ الموافقات والملخص المالي من تفاصيل الطلب؛ لا endpoint شخصي مستقل للدفعات |
| /employee/account | EmployeeLayout / Portal.PersonalOrdering | مخطط FE-05 | GET auth/me؛ POST auth/logout؛ رابط تغيير كلمة المرور |
| /admin و/admin/dashboard | AdministrationLayout / Portal.Administration | مدخل أولي FE-06 | GET daily-sessions/current؛ approvals/pending؛ reports/daily-financial?businessDate=yyyy-MM-dd |
| /admin/employees | AdministrationLayout / Portal.Administration | مخطط FE-06 | GET/POST employees؛ GET/PUT employees/{id:guid}؛ PATCH employees/{id}/status؛ POST employees/{id}/reset-password؛ EmployeeSummaryDto / EmployeeDetailDto |
| /admin/menu | AdministrationLayout / Portal.Administration | مخطط FE-06 | GET/POST food-categories؛ PUT food-categories/{id}؛ PATCH /status؛ GET food-items وfood-items/menu وfood-items/{id}؛ POST food-items؛ PUT food-items/{id}؛ PATCH /price و/availability؛ POST /archive؛ FoodCategoryDto / FoodItemDto |
| /admin/settings | AdministrationLayout / Portal.Administration | مخطط FE-06 | GET/PUT system-settings: SystemSettingDto / UpdateSystemSettingRequestDto؛ CompanyName، RestaurantName، RestaurantPhone، DailyBudget، AllowedBudgetExcess، OpeningTime، ClosingTime، RowVersion؛ TimeZoneId وCurrencyCode للقراءة |
| /admin/sessions | AdministrationLayout / Portal.Administration | مخطط FE-07 | GET daily-sessions: DailySessionsQueryDto → PagedResponseDto<DailySessionSummaryDto>؛ الفتح والإغلاق بواسطة scheduler فقط |
| /admin/sessions/{dailySessionId:int} | AdministrationLayout / Portal.Administration | مخطط FE-08 | GET daily-sessions/{id} و/export/preview؛ POST /export مع RowVersion → application/pdf؛ GET /export/pdf؛ POST /complete: CompleteDailySessionRequestDto → DailySessionDetailDto |
| /admin/approvals | AdministrationLayout / Portal.Administration | مخطط FE-07 | GET approvals/pending؛ POST approvals/{orderId}/approve و/reject: OrderApprovalDecisionRequestDto؛ GET approvals/history؛ PendingApprovalOrderDto.IsSelfApproval وOrderApprovalHistoryDto.IsSelfApproval |
| /admin/orders | AdministrationLayout / Portal.Administration | مخطط FE-07 | GET orders: AdminOrdersQueryDto → PagedResponseDto<OrderSummaryDto>؛ GET orders/{id} للقراءة الإدارية؛ لا طلب نيابة عن موظف |
| /admin/collections | AdministrationLayout / Portal.Administration | مخطط FE-08 | GET daily-sessions/{id}/collections؛ POST orders/{id}/collection: CollectOrderExcessRequestDto؛ POST order-payments/{id}/reverse: ReverseOrderPaymentRequestDto؛ GET order-payments |
| /admin/reports | AdministrationLayout / Portal.Administration | مخطط FE-09 | GET reports/daily-financial و/period-financial و/employee-participation؛ DailyFinancialReportDto / PeriodFinancialReportDto / EmployeeParticipationReportItemDto |
| /admin/audit-logs | AdministrationLayout / Portal.Administration | مخطط FE-09 | GET audit-logs: AuditLogsQueryDto → PagedResponseDto<AuditLogDto> |
| /Error و/not-found | MainLayout / عام | رسائل عربية تقنية | لا طلب API |

المسارات الشخصية تسمح Employee أو Admin لحسابه وحده. حساب MustChangePassword لا يصل لأي بوابة قبل إكمال التغيير.

لا توجد ضمن الـ53 نقطة API عمليات open-today أو open-for-date أو close اليدوية، ولا `/menu` أو `orders/my/today` أو `orders/{id}/payments` أو `export-pdf`. صُحّحت هذه الافتراضات في الجرد وخارطة الطريق؛ لا نضيف نقاط Backend لتوافقها.
