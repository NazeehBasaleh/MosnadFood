# مسند فود — معمارية الواجهة FE-01

تاريخ المراجعة: 2026-12-06. هذا أساس تقني للمراجعة قبل FE-02، وليس تنفيذًا لشاشات الأعمال.

## حدود المشاريع ونمط التشغيل

تطبيق واحد: `MosnadFood.Web`، بإطار .NET 10 وBlazor Interactive Server فقط. يعتمد على `MasnadFood.Core` لإعادة استخدام العقود الـ79 والتعدادات والتحقق والتسلسل. لا يعتمد على API أو EF ولا يفتح اتصال SQL.

المسار: المتصفح ← اتصال Blazor/SignalR ← خدمات الدائرة على خادم الواجهة ← HTTPS REST API ← قاعدة البيانات. لا يُرسل JWT إلى JavaScript أو browser storage أو HTML أو claims الواجهة، ولا يُضاف إلى روابط التنزيل.

## التنظيم المنفّذ

| المنطقة | المجلد / التخطيط | سياسة الوصول |
| :--- | :--- | :--- |
| مداخل المصادقة | `Components/Pages/Auth` / `MainLayout` | login وaccess-denied عامان؛ change-password يستخدم Portal.PasswordChange |
| الإدارة | `Components/Pages/Administration` / `AdministrationLayout` | Portal.Administration |
| الطلب الشخصي | `Components/Pages/Employee` / `EmployeeLayout` | Portal.PersonalOrdering |

يطبّق كل مجلد بوابة سياسته وتخطيطه في `_Imports.razor` حتى ترثهما الصفحات الجديدة. لا توجد مسارات catch-all توحي بأن شاشات غير منفّذة متاحة.

الإدارة مخصّصة لتخطيط Desktop First: شريط جانبي وجداول كثيفة في FE-02. الموظف مخصّص لتخطيط Mobile First: مهمة يومية واحدة وتنقل مختصر في FE-02. المنفّذ حاليًا تخطيطان أوليان وروابط انتقال، دون sidebar أو مكونات أعمال مكتملة. يحتفظ Admin بإمكانية الوصول إلى طلبه الشخصي حتى إن كانت قائمة أدواره تحتوي Admin فقط. لا يوجد اختيار لموظف آخر عند الطلب.

## المصادقة والتفويض

- `IAuthSessionAccessor` و`IApiClient` و`CircuitAuthenticationStateProvider` و`IdempotentOperationTracker` خدمات Scoped لكل دائرة. لا توجد حالة مستخدم Singleton.
- يحوّل provider بيانات `CurrentUserDto` الموثوقة من استجابة API إلى هوية .NET؛ لا يفك JWT ويثق بمحتواه محليًا ولا يحتاج مفتاح توقيع Backend.
- السياسة الإدارية تشترط حسابًا مصادقًا ونشطًا ودور Admin وإكمال تغيير كلمة المرور. سياسة الطلب الشخصي تقبل Employee أو Admin بنفس الشروط. سياسة تغيير كلمة المرور تسمح بالحساب النشط قبل إكمال التغيير.
- `AuthorizeRouteView` يحجب التنقل داخل الدائرة. middleware المصادقة والتفويض يحمي الطلب المباشر للمسارات المحمية ويحوّل المجهول إلى login. إعداد cookie موجود للاستجابة لتحديات HTTP فقط؛ FE-01 لا يُصدر cookie ولا ينفّذ login.
- prerender معطّل عند حد `Routes` و`HeadOutlet` لتفادي اختلاف هوية SSR عن هوية الدائرة وتكرار الطلبات. لا يُستخدم persisted component state لحفظ أسرار.
- JWT محفوظ في ذاكرة الخادم فقط. انتهاء صلاحيته عند القراءة يمسح الجلسة، وأي HTTP 401 يمسحها حتى إذا كان الخطأ HTML أو ذا رمز غير معروف.
- إعادة تحميل الصفحة أو إنشاء دائرة جديدة تبدأ بجلسة مجهولة. إعادة الاتصال بالدائرة نفسها تتبع عمر الدائرة في Blazor. تسجيل الدخول وتغيير كلمة المرور والخروج العالمي والتحقق الدوري من `auth/me` والتنقل التلقائي بعد المصادقة ضمن FE-03؛ لم تُنفّذ في FE-01.
- إذا أُضيف استمرار عبر إعادة التحميل في FE-03، فيجب استخدام معرف جلسة عشوائي opaque داخل HttpOnly/Secure cookie، مع JWT في مخزن الخادم، وحماية CSRF للعمليات. لا يوضع JWT نفسه داخل cookie.
- سياسات API الحية تبقى المرجع النهائي للدور والتعطيل وSecurityStamp والملكية؛ حجب الروابط وحده لا يجيز عملية.

## HTTP والعقود والأخطاء

`ApiClientOptions` و`FrontendHostOptions` مع `ValidateOnStart`، وإعداد Production مستقل بالعناوين المعتمدة. عميل مسمى عبر IHttpClientFactory؛ handler لا يقرأ جلسة المستخدم من نطاقه المجمّع، بل يستقبل JWT عبر `HttpRequestMessage.Options` لكل طلب.

عنوان القاعدة ينتهي بـ `/api/v1/`، والمسارات نسبية مثل `health/live`. يرفض العميل الروابط المطلقة و/ البادئة والخروج بـ .. والمسارات المشفّرة غير المسموحة وإعادة بادئة api/v1. التحويل التلقائي HTTP redirect معطّل. HTTPS إلزامي، عدا HTTP loopback في Development.

`ContractJsonSerializerOptions.Default` مشترك، دون نسخ DTOs. يدعم camelCase وstring enums الصارمة وDateOnly وTimeOnly وUTC DateTimeOffset وdecimal وRowVersion Base64. الوقت التجاري Asia/Aden والعملة YER كما في Backend.

`ArabicApiErrorMapper` يعالج ProblemDetails وHTML غير المتوقع وأخطاء النقل دون عرض body أو exception للمستخدم. تُحفظ errors وtraceId لتوظيفها في مكونات FE-02/03. مكونات العرض العامة وإدارة أخطاء الحقول ليست ضمن هذه المرحلة.

## دورة تطوير كل شريحة لاحقة

مراجعة Controller وDTO الفعليين ← تصميم حالات تحميل/فراغ/نجاح/فشل/تعطيل ← تنفيذ Razor ← ربط API الفعلي ← التحقق من الرحلة ← إصلاح العيوب ← تسجيل الدليل. لا تُعد استجابات الاختبارات المعزولة إثباتًا لنجاح التكامل البعيد.

مرجع التنفيذ: [دليل HTTP](FrontendApiIntegration.md)، [المسارات](FrontendRoutes.md)، [المشكلات](IntegrationIssues.md)، [التقرير العربي](FE-01ImplementationReport.ar.md).
