# مسند فود — دليل HTTP والتكامل FE-01

## الإعداد بحسب البيئة

| الخيار | القيمة المعتمدة / القاعدة |
| :--- | :--- |
| FrontendHost:PublicBaseUrl | https://mosnadfood.runasp.net/ |
| ApiClient:BaseUrl | https://mosnadfoodapi.runasp.net/api/v1/ |
| TimeoutSeconds | 30؛ المسموح 5..120 |
| PdfTimeoutSeconds | 90؛ المسموح 10..180 |
| Production AllowedHosts | mosnadfood.runasp.net |

ملفات `appsettings.json` و`appsettings.Development.json` و`appsettings.Production.json` لا تحتوي أسرارًا. الأولوية القياسية: الإعداد العام ثم ملف البيئة ثم environment variables / command line. لتوجيه التطوير إلى API محلي معتمد اضبط `ApiClient__BaseUrl=http://localhost:<port>/api/v1/` في Development فقط. القيمة الافتراضية للتطوير هي API المعتمد وليست خادمًا محليًا مفترضًا.

حُذف fallback القديم `ApiBaseUrl` لتجنّب غموض بادئة الإصدار. تستخدم كل الخدمات مسارات مثل `orders/my-today` و`health/live` دون `api/v1/` أو / في البداية. تفشل الإعدادات غير الصالحة عند بدء التشغيل. أي تغيير لعنوان الإنتاج يجب أن يكون قرارًا تشغيليًا صريحًا.

## استخدام العقود

```csharp
// مثال استهلاك مستقبلي للعقد الحقيقي؛ شاشة الطلب ليست منفّذة في FE-01.
var result = await apiClient.GetAsync<MyTodayOrderDto>(
    "orders/my-today", cancellationToken: cancellationToken);
```

العميل المتخصص المنفّذ حاليًا هو `IHealthApiClient`. تضاف واجهات كل ميزة مع شريحتها، دون بناء جميع العملاء أو الصفحات مسبقًا. `IApiClient` يتيح GET/POST/PUT/PATCH/DELETE وJSON وPDF.

يُعاد استخدام `MasnadFood.Core.Contracts.Common.ContractJsonSerializerOptions.Default`: camelCase، أعداد decimal دون تحويل نصي، enums نصية مع رفض الأرقام والأسماء المجهولة، DateOnly وTimeOnly وUTC DateTimeOffset. يحتفظ العميل بسلسلة RowVersion كما أعادها الخادم. QueryStringBuilder يستخدم ISO والتوقيت UTC وترميز query.

## أمن النقل ودورة الطلب

- العميل Scoped؛ يحمل كل طلب token الخاص بدائرته في request options، ويضيفه handler إلى Authorization. لا يوجد Authorization افتراضي مشترك.
- الصحة تستخدم `requiresAuthentication: false` فلا تُرسل JWT حتى عند وجود جلسة.
- يُرفض أي مسار يخرج عن API-relative resource path قبل الإرسال؛ redirects معطّلة.
- مهلة linked CancellationTokenSource لكل طلب مع مهلة PDF منفصلة وإلغاء من المستدعي.
- لا retries تلقائية للعمليات. IsRetryable إرشاد للواجهة وليس إذنًا بإعادة POST عشوائيًا.
- خدمات التتبع والتحكم في الإرسال موجودة؛ الاستفادة الفعلية في الشاشات المالية تأتي مع شريحتها.

## معالجة الفشل المشتركة

| النتيجة | التعامل |
| :--- | :--- |
| 400 / VALIDATION_ERROR | ApiError عربي مع FieldErrors للحقول |
| 401 بأي body أو errorCode | مسح جلسة الدائرة؛ تحديث هوية الواجهة إلى مجهول؛ حارس المسار يعرض مدخل login |
| 403 / AUTH_PASSWORD_CHANGE_REQUIRED | RequiresPasswordChange؛ FE-03 ينسّق التوجيه وتحديث auth/me |
| 403 بقية الحالات | رسالة صلاحيات أو تعطيل حساب |
| 404 | حالة مورد غير موجود؛ لا تحويلها إلى نجاح فارغ |
| 409 | RowVersion / revision / السعر؛ تحديث الحالة وطلب تأكيد المستخدم مجددًا |
| 423 / 429 | قفل مؤقت / حد طلبات؛ رسالة عربية |
| 500 / 503 أو HTML استضافة | رسالة آمنة؛ لا عرض raw body أو stack trace |
| timeout / network / cancellation / JSON غير مطابق | فئات منفصلة دون ادعاء اكتمال العملية |

التفاصيل الفنية تبقى للتشخيص الآمن. لا يكتب العميل JWT أو كلمات المرور إلى السجلات. يحافظ الخطأ على traceId إن قدّمه API. تصنيف DomainRule يعتمد errorCode الفعلي؛ لا يُفترض أن جميع مخالفات العمل تستخدم 422، فكثير منها 409.

## التزامن والمال والملفات

عند إعادة التحصيل/العكس بعد timeout احتفظ بنفس OperationId **وبنفس كامل payload**. التتبع الحالي يحفظ المعرف ضمن الدائرة؛ على شريحة FE-08 تجميد payload ومنع تعديل الملاحظة/السبب أثناء حسم محاولة غير مؤكدة، وإعادة جلب السجل بعد فقدان الدائرة قبل بدء عملية جديدة.

PDF الفعلي: `POST daily-sessions/{id}/export` مع ConcurrencyCommandDto، و`GET daily-sessions/{id}/export/pdf` للتنزيل التاريخي. يحفظ العميل البايتات على الخادم ويتحقق من content-type واسم الملف؛ جسر التنزيل إلى المتصفح ضمن FE-08 ولم يُنفّذ هنا.

DeliveryFee null تعني «غير محددة بعد»، والشركة تتحملها خارج ميزانية الموظف. لا تُعاد الحسابات المالية الموثوقة داخل العميل.

## التحقق الفعلي دون كتابة بيانات

```powershell
dotnet run --project MosnadFood.Web/MosnadFood.Web.csproj --no-build --no-launch-profile -- --verify-api --environment Production
```

يرسل الأمر GET للصحة عبر نفس DI وHttpClient والتسلسل ومعالجة الأخطاء، ثم يطبع نتيجة آمنة ويخرج بـ0 للصحة Healthy لكليهما، أو 1 للفشل. لا يشغّل Kestrel ولا Backend ولا seeders ولا scheduler. لا يثبت `health/ready` وجود الأدوار أو الإعدادات أو المسؤول. آخر نتيجة فعلية وتاريخها في [التقرير](FE-01ImplementationReport.ar.md).
