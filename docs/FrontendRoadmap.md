# مسند فود — خارطة تطوير الواجهة

كل مرحلة شريحة رأسية: مراجعة العقود، تصميم الحالات، تنفيذ UI، ربط API الحقيقي، تحقق الرحلة، إصلاح عيوب التكامل وتسجيل دليل فعلي. لا نشر تلقائي.

| المرحلة | النطاق | الحالة / الاعتماد |
| :--- | :--- | :--- |
| FE-01 | المعمارية، فحص المشروع وSCSS، إعداد API، HTTP والعقود والأخطاء، أساس المصادقة والسياسات، فصل البوابتين، جرد المسارات، فحص الاتصال وسجل المشكلات وخطة التهيئة | تنفيذ تقني مكتمل للمراجعة؛ الاتصال البعيد يعيد 500. [التقرير العربي](FE-01ImplementationReport.ar.md) |
| FE-02 | أغلفة RTL المتجاوبة: إدارة Desktop First وموظف Mobile First وتبديل البوابات؛ StatusBadge وMoneyDisplay YER وApiErrorBanner وBudgetMeter وConfirmActionModal وDataPager وEmptyState | **لم تبدأ؛ تنتظر مراجعة FE-01** |
| FE-03 | login، تغيير كلمة المرور مع الرمز البديل، الخروج العالمي، auth/me، عمر الدائرة وإعادة التحقق والتوجيه، CSRF واستمرار آمن عند الحاجة | API مستضاف وصحي؛ seeders وbootstrap-admin ببيانات المالك؛ تدوير SQL قبل الإنتاج |
| FE-04 | غداء اليوم والقائمة والسلة وميزانية الموظف وحفظ draft وsubmit وrevise وcancel؛ حالات الفتح والإغلاق أثناء المراجعة وتغيّر السعر | FE-02 وFE-03؛ food-items/menu وorders/my-today |
| FE-05 | سجل الطلبات الشخصي وتفاصيل الطلب والحساب | orders/my-history وorders/{id} وauth/me |
| FE-06 | لوحة الإدارة والإعدادات والموظفون والقائمة | Admin وسياسات Backend الحية؛ CRUD المعتمد فقط |
| FE-07 | تصفّح الجلسات والطلبات والموافقات وتاريخها | GET daily-sessions؛ الفتح والإغلاق آليان عبر scheduler؛ **لا endpoints يدوية** |
| FE-08 | التحصيل والعكس ودفتر المدفوعات وتصدير PDF والإتمام Normal/ZeroOrder | daily-sessions/{id}/export و/export/pdf و/complete؛ OperationId ثابت لنفس payload |
| FE-09 | التقارير اليومية والفترية والمشاركة والتدقيق والتحقق الشامل وتجهيز النشر | reports/daily-financial و/period-financial و/employee-participation وaudit-logs |

الـBackend baseline المعتمد يبقى 53 endpoint و12 controller و79 DTO و12 entity و17 table و3 migrations و286 اختبارًا ناجحًا بحسب تسليم API-14. اختبارات الواجهة مستقلة ولا تعني إعادة اعتماد Backend أو تشغيله على الإنتاج.
