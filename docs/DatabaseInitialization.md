# مسند فود — إجراء تهيئة db85388 قبل الاستخدام الإنتاجي

هذه خطة تشغيل للمراجعة؛ **لم تُنفّذ على القاعدة البعيدة خلال FE-01**. آخر حالة متحققة من تسليم API-14: ثلاث migrations مطبّقة، Roles=0 وSystemSettings=0 وUsers=0. لا تُعد هذه الأعداد قراءة جديدة.

## المتطلبات

1. تدوير كلمة مرور SQL المكشوفة تاريخيًا في حساب الاستضافة، وإبطال القديمة، وتحديث مخزن الأسرار المعتمد. لا تُنشر الأسرار في ملفات المستودع أو command history أو السجلات.
2. أخذ نسخة احتياطية واختيار نافذة صيانة، وإيقاف نسخ API/scheduler وإبقاء المرور مغلقًا أثناء التهيئة. يشغّل الإجراء مسؤول واحد.
3. تأكيد اسم الخادم الفعلي من لوحة الاستضافة، وليس اسم القاعدة وحده، واستخدام سر الاتصال المدوّر في environment متغير العملية `ConnectionStrings__DefaultConnection` عبر قناة الأسرار المعتمدة. يجب أن يشير Initial Catalog إلى `db85388`. لا تستخدم fallback أو test harness.
4. استخدام إصدارات assemblies الموافق عليها من Core/EF/API، وتهيئة خيارات Production وJWT لدى API. لا تطبّق migrations ولا EnsureCreated ولا scripts لبيانات تجريبية.
5. يزوّد المالك بيانات المسؤول الحقيقية بنفسه. لا توجد بيانات افتراضية أو حساب مُخترع في الإجراء.

## لماذا لا يكفي تشغيل API أو bootstrap-admin؟

المراجعة الفعلية لـ `MasnadFood.Api/Program.cs` و`Extensions` تؤكد أن startup لا يستدعي `DatabaseSeeder.SeedAsync`. كذلك يشترط `InitialAdminBootstrapService` وجود دورَي Admin وEmployee قبل إنشاء المستخدم. لذلك ترتيب التشغيل هو seeders أولًا ثم CLI، ولا يُفترض أن أيًا منهما يشغّل الآخر.

أُضيفت أداة مشغّل منفصلة `tools/MosnadFood.DatabaseInitialization` تستدعي `DatabaseSeeder` الموجود. لا تغيّر Backend ولا تنفّذ منطقًا بديلًا للبذر ولا تنشئ مستخدمين أو جلسات أو أصنافًا. ليس لها web host أو scheduler.

## تجهيز الأداة وفحصها

بوجود مخرجات EF/Core المعتمدة محليًا، يمكن بناء الأداة فقط دون إعادة بناء مشاريع Backend:

```powershell
dotnet build tools/MosnadFood.DatabaseInitialization/MosnadFood.DatabaseInitialization.csproj -p:BuildProjectReferences=false
dotnet tools/MosnadFood.DatabaseInitialization/bin/Debug/net10.0/MosnadFood.DatabaseInitialization.dll --help
```

لا يُعيد --help فتح قاعدة البيانات. نفّذ الأوامر التالية **في نافذة الصيانة بواسطة المشغّل بعد تجهيز السر**؛ لم ينفذها الوكيل على remote:

```powershell
# الوضع الافتراضي للقراءة فقط:
dotnet tools/MosnadFood.DatabaseInitialization/bin/Debug/net10.0/MosnadFood.DatabaseInitialization.dll --confirm-database db85388

# بعد مراجعة نتيجة الفحص والنسخة الاحتياطية:
dotnet tools/MosnadFood.DatabaseInitialization/bin/Debug/net10.0/MosnadFood.DatabaseInitialization.dll --confirm-database db85388 --apply
```

تحقّق الأداة من اسم القاعدة في configuration ثم `SELECT DB_NAME()`، ومن تطابق أسماء migrations المطابقة تمامًا للموجودة في assembly وعددها ثلاثة. تتوقف قبل أي كتابة عند الاختلاف؛ لا تضيف أو تطبّق أو تُرجع migrations.

الوضع الافتراضي يطبع الأعداد فقط. --apply يستدعي seeders الحالية ضمن transaction Serializable واحدة: دورا Admin/Employee والإعداد الافتراضي Id=1 فقط. يحافظ على الإعداد الموجود، ولا يعيد ضبطه. عند فشل قبل commit تتراجع الكتابات غير المثبّتة. بعد نجاح أول تشغيل لقاعدة فارغة يُتوقع Roles=2 وSystemSettings=1 وUsers=0. أعد الفحص بعد أي فشل غير واضح بدل إعادة أي إجراء عشوائي.

**الإعداد الافتراضي ليس إعدادًا تشغيليًا مكتملًا**: RestaurantName وAllowedBudgetExcess وOpeningTime تظل غير مكتملة؛ لا تُخترع قيمها لتفعيل scheduler.

## إنشاء أول مسؤول بالأمر الموجود

من مجلد توزيع API المعتمد، وبعد التأكد من Roles=2، استخدم CLI الحالي. المتغيرات التالية يدخلها المالك وليست أمثلة لبيانات أشخاص:

```powershell
$adminUserName = Read-Host 'اسم دخول المسؤول الحقيقي'
$adminFullName = Read-Host 'الاسم الكامل الحقيقي'
$adminPhone = Read-Host 'رقم الهاتف الحقيقي'
$adminGender = Read-Host 'Male أو Female كما حدده المالك'

dotnet ./MasnadFood.Api.dll bootstrap-admin --username $adminUserName --full-name $adminFullName --phone $adminPhone --gender $adminGender --confirm-database db85388
```

الأمر يطلب كلمة مرور مؤقتة بإدخال console مخفي مع تأكيدها. **لا تمرّر --password أو -p**. في التنفيذ غير التفاعلي استخدم `MASNADFOOD_BOOTSTRAP_ADMIN_PASSWORD` من قناة الأسرار فقط ثم أزله من بيئة العملية. لا تعرضه أو تضعه في الأمر.

CLI الحالي يؤكد قاعدة الاتصال الحية داخل transaction ويقفل إنشاء المسؤول الأول ويرفض إن وُجد مسؤول. ينشئ حسابًا فعليًا واحدًا بدورَي Admin وEmployee وMustChangePassword=true ويسجل InitialAdministratorCreated. لا يُستخدم لإنشاء موظفين وهميين.

## التحقق بعد التهيئة

- ثلاث migrations نفسها دون زيادة؛ Roles=2 وSystemSettings=1؛ حساب المسؤول الموافق عليه موجود ونشط وبدورَي Admin وEmployee وMustChangePassword=true.
- تسجيل الدخول عبر auth/login، ثم تغيير كلمة المرور عبر auth/change-password. الاستجابة **200 LoginResponseDto برمز جديد**؛ تصبح الرموز القديمة ملغاة. لا تسجّل الرموز أو تطبعها.
- يزوّد المالك قيم إعداد المطعم والميزانية والحد المسموح ووقت الفتح، وتُحفظ عبر endpoint system-settings القائم بمصادقة المسؤول وRowVersion. هذه ليست بيانات مصطنعة ولا يجري الوكيل هذه التعديلات ضمن FE-01.
- بعد ذلك فقط فعّل التشغيل المستمر للـ API والسماح بالمرور؛ اختبر live وready وتحقق من IsConfigured وحالة scheduler من قناة التشغيل. ready وحده يختبر اتصال SQL ولا يثبت اكتمال التهيئة.
- طبّق فصل صلاحيات SQL runtime وقيود append-only الموثّقة في [ProductionDeployment](ProductionDeployment.md)، وإعداد IIS AlwaysRunning/Idle timeout=0 ودعم SignalR للواجهة.
- التراجع التشغيلي: إبقاء المرور مغلقًا وتشخيص الفشل؛ لا حذف تلقائي للسجلات أو عكس ترحيلات. تُستخدم النسخة الاحتياطية بقرار المشغّل عند الحاجة.

حماية السر الحالية محفوظة: `FallbackConnection = null`. لا يطلب هذا الإجراء إعادة السر القديم أو استخراجه من Git.
