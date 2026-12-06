# مسند فود — فحص نظام التصميم القائم FE-01

المصدر المعتمد: `MosnadFood.Web/wwwroot/css/design-system/`. لم تُعدّل ملفات SCSS أو CSS المجمّع في هذه المرحلة. تمت مراجعة التقسيم والعلاقات والربط الفعلي في App.razor؛ لا ادعاء بإتمام تصميم FE-02 أو فحص بصري لجميع الحالات.

| الملف | المسؤولية والقرار |
| :--- | :--- |
| _primitives.scss | الألوان والمقاييس الخام: magenta الأساسي #E71467 والثانوي #EC136E ودرجات الرمادي والحالات؛ يُعاد استخدامها |
| _dimensions.scss | تباعد 0..64px، radii 8/12/16/24، حد لمس 48px، sidebar **264px**، container 1320px، نقاط 576/768/992/1200 |
| _tokens.scss | طبقة semantic --mf-* للسطوح والنصوص والحدود والحالات والظلال والحركة، مع dark overrides |
| _typography.scss | Readex Pro 300..700، النص الأساسي 15px، line-height 1.6، أرقام tabular وBiDi isolation |
| _mixins.scss | responsive وfocus ring وsurface card وtruncate وtabular numbers |
| _components.scss | mf-btn وmf-link وmf-card وmf-field وmf-input/select/textarea وmf-badge وmf-pill وmf-table؛ أساس FE-02 |
| mosnadfood.scss | نقطة الدخول عبر @use للـtokens والtypography والcomponents، ونطاق .mf-app |
| mosnadfood.css | CSS المجمّع الموجود مربوط بعد Bootstrap RTL وapp.css؛ لا أداة Sass أو package.json مثبتة للمشروع حاليًا |

التطبيق يضع lang=ar وdir=rtl، ويحمّل Bootstrap RTL وReadex Pro ثم النظام الموجود. أُزيلت قواعد قالب Blazor العامة من app.css لصالح tokens الحالية، مع إبقاء قواعد المضيف ورسالة فشل الدائرة المخفية افتراضيًا. عُرّبت رسائل إعادة الاتصال الموجودة، دون تغيير protocol أو ملف JavaScript.

في FE-02 تُبنى المكونات المشتركة فوق هذا النظام، مع خصائص CSS منطقية وtouch targets وترتيب لوحة المفاتيح وحالات loading/empty/error/disabled/success. يُتحقّق من تباين ألوان النصوص الفعلية والتركيز بصريًا قبل اعتماد واجهات الأعمال. تصميم الإدارة Desktop First وتصميم الطلب الشخصي Mobile First؛ التخطيطان في FE-01 مداخل تنظيمية فقط.

فحص المتصفح التفاعلي لم يكتمل: أداة المتصفح أعادت `The browser access host is unavailable`. اختبارات HTML/التفويض والـHTTP موثّقة بصورة مستقلة؛ لا تُقدّم كبديل عن فحص بصري لاحق.
