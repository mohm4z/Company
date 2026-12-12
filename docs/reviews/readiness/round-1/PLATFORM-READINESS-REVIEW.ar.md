# مراجعة جاهزية منصة الـMicroservices للتشغيل المؤسسي

**جولة المراجعة** الأولى · **تاريخ المراجعة** 9 ديسمبر 2026 · **النسخة** `main @ d9f2518`

**القرار المقترح:** استمروا في استخدام Inventory وSales كخدمتين مرجعيتين، وخصصوا أول مرحلة هندسية لإثبات أن نفس العملية تظل صحيحة عند تشغيل نسختين، وتعطل أحد المكونات، ونشر إصدار جديد. أكبر مخاطرتين ظاهرتين في الكود هما تنافس ناشري الـoutbox على نفس الصفوف، وتنسيق تجديد الجلسات داخل نسخة واحدة من الـBFF. إضافة نسخ خلف موزّع حمل تُظهر المشكلتين حتى عند عدد مستخدمين صغير.

غطّت المراجعة الواجهة، والـBFF، والمكتبات المشتركة، وIdentity وAuthorization وAudit، وخدمتي الأعمال، وإعدادات البيانات والمراسلة والنشر والاختبارات. Payments ما زالت scaffold، وFiles وMasterData وNotification وScheduler وWorkflow مساحات محجوزة. وجودها بهذا الشكل لا يعطّل إثبات جاهزية المنصة. تقييم البنية التحتية يخص ما يمكن إعادة بنائه من هذا المستودع؛ قد تدير فرق أخرى أجزاء منها خارجه. لم تُقَس في هذه المراجعة سعة الإنتاج أو p95/p99 أو نسبة الإتاحة.

## ما يستحق الحفاظ عليه

- **مسار القراءة قصير.** المتصفح يدخل من YARP، والخدمة تقرأ من Oracle schema تملكها. Sales يحتفظ بنسخة محلية من المخازن، فيستطيع عرضها أثناء تعطل Inventory. التحقق من JWT والصلاحيات محلي في المسار المعتاد، مما يقلل الاعتماد على نداء متزامن لخدمة مركزية في كل طلب. [Sales read model](../../../../backend/Services/Sales/src/Sales.Infrastructure/Persistence/ReadModels/WarehouseReadStore.cs) · [التحقق من التوكن](../../../../backend/BuildingBlocks/BB.Security/PlatformAuthenticationExtensions.cs)
- **الكتابة وتسليم الأحداث لهما أساس متين.** الـoutbox يحفظ نية النشر مع التغيير، والـinbox يحفظ أثر المعالجة ومعرّف الرسالة معًا قبل تخزين الـoffset. الـproducer يستخدم idempotence و`acks=all`. هذه الخصائص تسمح بالتعافي من إعادة التسليم، مع بقاء مسؤولية ترتيب الأحداث والتعافي من الرسائل المعيبة. [تسجيل الـoutbox](../../../../backend/Services/Inventory/src/Inventory.Infrastructure/DependencyInjection.cs) · [Producer](../../../../backend/BuildingBlocks/BB.Messaging/KafkaProducer.cs) · [Inbox](../../../../backend/BuildingBlocks/BB.Messaging/Inbox/KafkaInboxConsumer.cs)
- **يمكن تتبع شكوى مستخدم عبر النظام.** الواجهة ترسل `traceparent`، والـgateway والخدمات يسجلون مدة الطلب وحالته، وسياق التتبع ينتقل عبر Kafka. يوجد error ID، وبحث جاهز في Kibana، ومسار Audit مستقل مع keyset paging وretention. المنصة تملك بداية جيدة لتحديد أين ذهب الوقت وأي تغيير تأثر. [HTTP client](../../../../frontend/src/shared/api/httpClient.ts) · [Request logging](../../../../backend/BuildingBlocks/BB.Observability/RequestLogging/RequestLoggingMiddleware.cs) · [إعدادات الرصد](../../../../backend/observability) · [Audit integration tests](../../../../backend/Platform/Audit/tests/Audit.IntegrationTests)

## الفجوات مرتبة حسب أثرها

**P0** قبل الاعتماد على تشغيل متعدد النسخ أو خدمة مستخدمين حقيقيين. **P1** قبل توسيع الحمل أو تعميم النمط على فرق أخرى. الأولويات مقترحة لهذا المشروع.

### 1. P0 · تشغيل ناشر الـoutbox بأكثر من نسخة

يسجل `AddKafkaOutbox` عامل نشر في كل host. يقرأ العامل أقدم دفعة معلّقة، ويرسل الرسائل بالتتابع، ثم يحفظ حالة الدفعة. الكود نفسه يوثّق افتراض النسخة الواحدة. يمكن لناشرين اختيار نفس الصفوف قبل أن يحفظ أي منهما النتيجة. الـinbox يحمي المستهلك الملتزم به من تكرار الأثر لنفس المعرّف، لكن تكرار الإرسال يستهلك السعة ويعقّد ترتيب الأحداث. وفشل إرسال أول صف يوقف بقية الدفعة، حتى للمفاتيح الأخرى. [OutboxPublisher](../../../../backend/BuildingBlocks/BB.Messaging/Outbox/OutboxPublisher.cs) · [تسجيل العامل](../../../../backend/BuildingBlocks/BB.Messaging/DependencyInjection.cs)

**ما يُنفّذ:** ابدأوا بناشر فعّال واحد لكل schema مع تولّي نسخة أخرى تلقائيًا عند تعطله، أو صمموا حجزًا ذريًا للصفوف بمهلة قابلة للاسترداد وحفظ الترتيب لكل مفتاح. مجرد تقسيم الصفوف بين العمال قد يرسل تحديثين لنفس المفتاح بترتيب معكوس. **اختبار القبول:** شغّلوا نسختين من Inventory، واكتبوا تحديثات متتالية لنفس المخزن ولمخازن أخرى. أوقفوا الناشر بين إقرار Kafka وتسجيل النجاح في Oracle. بعد التعافي يجب أن يفرغ التراكم، وتتطابق حالة Sales مع Inventory، ويظل أثر كل تغيير في Audit مرة واحدة.

### 2. P0 · استمرارية الجلسة عند تبديل نسخة الـBFF

يجمع `RefreshCoordinator` الطلبات المتزامنة لنفس refresh token في قاموس محلي. عند وصول طلبين لنسختين يمكن أن تطلب كلتاهما تدوير التوكن أحادي الاستخدام. كذلك يعتمد فك كوكيز تسجيل الدخول والتجديد على Data Protection؛ يضبط التسجيل اسم التطبيق، ولا يظهر ضمن النشر مخزن مفاتيح مشترك دائم. النتيجة المحتملة خروج مستخدمين أثناء التوسع أو الـrolling deployment. [RefreshCoordinator](../../../../backend/BFF/Web.Bff/Auth/RefreshCoordinator.cs) · [تسجيل Data Protection](../../../../backend/BFF/Web.Bff/Auth/BffAuthServiceCollectionExtensions.cs) · [الكوكيز](../../../../backend/BFF/Web.Bff/Auth/AuthCookies.cs)

**ما يُنفّذ:** مفاتيح دائمة مشتركة بين نسخ كل تطبيق، مع عزل حلقات المفاتيح حسب التطبيق والبيئة، وتنسيق ذري قصير العمر يعيد نتيجة التجديد المسموح بمشاركتها ويحترم الإلغاء عند الخروج. اختبروا login وcallback وrefresh على نسخ مختلفة، وتجديدًا متزامنًا من تبويبين، ثم إيقاف نسخة أثناء النشر وتسجيل الخروج. يجب أن تستمر الجلسة الصحيحة وتظل الجلسة الملغاة غير قابلة للتجديد. [مرجع إعداد Data Protection](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-10.0)

### 3. P0 · الـreadiness وصلاحية قرار التفويض أثناء الأعطال

كل نسخة تقرأ **كل المستخدمين وكل الـpartitions من البداية** وتحتفظ بالصلاحيات في الذاكرة. الفحص يصبح أخضر عندما تصل النسخة لنهاية كل partition لأول مرة. بعد ذلك يبقى `IsReady` مفعّلًا. لو انقطع استهلاك Kafka بعد الإحماء، يمكن استمرار قرار قديم بعد سحب صلاحية. عند cold start يحدث العكس، إذ قد يتأخر دخول نسخ جديدة للخدمة أثناء طفرة حمل. وفحص Sales الحالي لا يكشف تعطل Oracle الذي تحتاجه طلبات العملاء. [SnapshotConsumer](../../../../backend/Platform/Authorization/src/Platform.Authorization.Client/Cache/SnapshotConsumer.cs) · [PermissionCache](../../../../backend/Platform/Authorization/src/Platform.Authorization.Client/Cache/PermissionCache.cs) · [تسجيل فحص الجاهزية](../../../../backend/Platform/Authorization/src/Platform.Authorization.Client/DependencyInjection.cs) · [Sales API](../../../../backend/Services/Sales/src/Sales.Api/Program.cs)

**ما يُنفّذ:** اتفقوا على أقصى تأخير مقبول لسحب الصلاحية، وراقبوا الاتصال والـlag لكل partition مع إشارة دورية تؤكد حداثة القراءة حتى في وقت هدوء الأحداث. حدّدوا سلوك العمليات الحساسة عند تجاوز الحد. افصلوا liveness عن startup وعن readiness، واربطوا كل فحص بما تحتاجه الخدمة لتلبية الطلب. انقطاع Kafka وحده يمكن استيعابه لبعض الكتابات بالـoutbox ما دامت الصلاحيات ضمن السياسة والتراكم ضمن سعة التخزين. **اختبار القبول:** سحب صلاحية وقطع التغذية عن نسخة دافئة، ثم قياس آخر قرار مسموح، وزمن جاهزية نسخة باردة، واستهلاك الذاكرة عند حجم مستخدمين ممثل للمؤسسة.

### 4. P0 · مسار نشر قابل للتكرار وتحمّل فشل البنية التحتية

توجد Dockerfiles للخدمات، وإعدادات YARP تستخدم أسماء خدمات يمكن توجيهها عبر DNS. مجلدات Helm المتتبعة تحتوي على `.gitkeep`، ولا تظهر وصفة نشر متكاملة للـBFF والواجهة والخدمات أو pipeline إنتاج. ينفّذ Sales الـmigrations تلقائيًا في Development فقط. إعداد Kafka المحلي يشغّل broker واحدًا وreplication factor يساوي 1. فصل Oracle إلى schemas يعطي ملكية واضحة؛ تظل درجة عزل الأعطال مرتبطة بطريقة استضافة قاعدة البيانات فعليًا. [نشر Inventory](../../../../backend/Services/Inventory/deploy) · [عناوين YARP](../../../../backend/BFF/Web.Bff/appsettings.json) · [إقلاع Sales](../../../../backend/Services/Sales/src/Sales.Api/Program.cs) · [Kafka Compose](../../../../backend/docker-compose.kafka.yml)

**ما يُنفّذ:** اختاروا منصة المؤسسة أو اربطوا المستودع بتعريفاتها القائمة. سلّموا بيئة staging قابلة لإعادة الإنشاء، توضح توزيع النسخ على نطاقات عطل، TLS وservice discovery، حدود الموارد، graceful drain، وطريقة تقديم ملفات الواجهة وإرجاع إصدارها. اجعلوا migrations خطوة مستقلة واختبروا توافق النسختين القديمة والجديدة مع الـschema خلال النشر. حدّدوا topology وميزانية اتصالات Oracle، ونسخ Kafka وminimum in-sync replicas وretention حسب هدف المؤسسة. **اختبار القبول:** نشر من بيئة نظيفة، تحديث تدريجي ثم رجوع للتطبيق السابق، وفقد نسخة API أو broker في staging مع قياس الأثر والتعافي.

### 5. P1 · قياس الـlatency والـavailability من منظور المستخدم

الـlogs الحالية تسجل مدة كل طلب، وخطة الرصد تؤجل التتبع الموزع عبر OpenTelemetry/APM. لم يظهر تعريف SLO متتبع، أو لوحات وتنبيهات تشغيل تغطي tail latency والتشبع وتأخر الأحداث، أو baseline تحت حمل معلوم. لذلك لا توجد حاليًا إجابة رقمية موثوقة عن عدد المستخدمين أو الطلبات التي تتحملها المنصة. [RequestLoggingMiddleware](../../../../backend/BuildingBlocks/BB.Observability/RequestLogging/RequestLoggingMiddleware.cs) · [خطة الرصد](../../../plans/LOGGING-PLAN.md) · [إعداد Kibana](../../../../backend/observability/kibana)

| المسار | المؤشر الذي يُقاس | ما يكشف السبب |
|---|---|---|
| قراءة قائمة أو حفظ سجل من الـBFF | نسبة نجاح الطلبات المؤهلة، وp50/p95/p99 لكل route تحت حمل الذروة المتفق عليه | زمن الـgateway والخدمة وOracle، انتظار connection pool، الطلبات الجارية، CPU والذاكرة |
| إنشاء مخزن حتى ظهوره في Sales | زمن الانتقال من commit في Inventory حتى قابلية قراءته في Sales، ونسبة الأحداث المتأخرة | عمر أقدم outbox، معدل النشر، consumer lag، وزمن تطبيق الحدث |
| سحب صلاحية أو تجديد جلسة | أقصى تأخر للسحب عبر النسخ، نجاح التجديد وزمنه عند تبديل النسخة | حداثة الـsnapshots، وقت الإحماء، وفشل اتصال الـBFF بـIdentity |
| فتح شاشة من المتصفح | زمن ظهور البيانات للمستخدم وحجم الاستجابة ومعدل فشل المسار | فصل تحميل الواجهة والشبكة عن زمن API بواسطة رحلة متصفح اصطناعية |

**ما يُنفّذ:** قبل اختيار أرقام SLA، اتفقوا على معدل الذروة وتوزيع القراءات والكتابات وحجم البيانات ومدة نافذة القياس. عرّفوا الطلب المؤهل للنجاح وكيف تُحسب المهلات والرفض الناتج عن التشبع. اعتمدوا أهدافًا منفصلة للقراءة والكتابة وحداثة البيانات، وعيّنوا مالكًا وتنبيهًا عند الاستهلاك السريع لميزانية الخطأ. بعد أول baseline توضع الحدود الرقمية في بوابة الإصدار. [منهج تحديد SLO](https://sre.google/workbook/implementing-slos/)

### 6. P1 · ضبط الحمل داخل الـgateway وOracle

الـBFF يضبط مهلة 15 ثانية لعميل Identity، ويطبق حدودًا محلية لمسارات الدخول وبلاغات المتصفح. لا تظهر ميزانية مهلة لكل مسار أعمال أو حدود للتوازي أمام المسارات المكلفة. في Sales وInventory يجمع البحث بين `Contains` و`CountAsync` وoffset paging. وتعيد قائمة مخازن Sales النشطة كامل النتائج، بينما يقرأ republish كل المخازن ويضع أحداثها في transaction واحدة. وقت الذروة قد تزاحم أعمال الصيانة الطلبات التفاعلية على الذاكرة واتصالات Oracle. [BFF auth](../../../../backend/BFF/Web.Bff/Auth/BffAuthServiceCollectionExtensions.cs) · [Rate limiting](../../../../backend/BFF/Web.Bff/RateLimiting/AuthRateLimiting.cs) · [بحث العملاء](../../../../backend/Services/Sales/src/Sales.Infrastructure/Persistence/ReadModels/CustomerReadStore.cs) · [قائمة المخازن](../../../../backend/Services/Sales/src/Sales.Infrastructure/Persistence/ReadModels/WarehouseReadStore.cs) · [Republish](../../../../backend/Services/Inventory/src/Inventory.Application/Features/Warehouses/Commands/RepublishWarehouses/RepublishWarehousesCommandHandler.cs)

**ما يُنفّذ:** قيسوا خطط Oracle للصفحات العميقة والبحث ببيانات ممثلة، وجرّبوا cursor paging وبحثًا محدود النتائج حيث تسمح تجربة المستخدم. حوّلوا republish إلى دفعات تستأنف من checkpoint. خصصوا مهلة وتوازيًا لكل مسار، مع إلغاء العمل المتأخر وضبط إجمالي اتصالات جميع النسخ على قدرة Oracle. اجعلوا إعادة المحاولة محدودة بالوقت وبأمان إعادة العملية. في اختبار الحمل، شغّلوا republish مع حركة تفاعلية وقارنوا p99 والتشبع وزمن تفريغ التراكم قبل التعديل وبعده.

### 7. P1 · الرسائل المعيبة وإعادة البناء وسلامة الكتابة

يعيد الـconsumer محاولة بعض الأخطاء على نفس الـoffset بعد انتظار ثابت. عند JSON غير صالح أو event type مجهول، يستطيع التقدم وتسجيل الرسالة كمعالَجة، وعند غياب headers مطلوبة يسجل الخطأ ويتجاوزها. هذا مهم خصوصًا لأحداث التدقيق. كذلك يعيد republish إرسال المخازن الموجودة فقط. إذا غاب حدث حذف عن نسخة قديمة من Sales، لن يصحح إرسال المخازن الحالية وحده حالة ذلك المخزن. حماية الـinbox من التكرار لا تشمل إعادة إرسال أوامر HTTP بعد انقطاع الاستجابة، ولا تمنع تعديلين متزامنين من الكتابة على نفس السجل. [KafkaInboxConsumer](../../../../backend/BuildingBlocks/BB.Messaging/Inbox/KafkaInboxConsumer.cs) · [Warehouse projection](../../../../backend/Services/Sales/src/Sales.Application/IntegrationEventHandlers/Inventory/WarehouseEventsHandler.cs) · [Warehouse mapping](../../../../backend/Services/Inventory/src/Inventory.Infrastructure/Persistence/Configurations/WarehouseConfiguration.cs)

**ما يُنفّذ:** حدّدوا قواعد retry والحجر الدائم وإعادة المعالجة لكل نوع حدث، خصوصًا عندما يكون الترتيب مطلوبًا. احفظوا الرسالة المعيبة وسببها قبل التقدم، ووفّروا replay مدققًا واختبار توافق للعقود بين الإصدارين. صمموا reconciliation يشمل الحذف، وحددوا مدة الاحتفاظ بصفوف inbox/outbox مقارنة بأقصى نافذة replay. للكتابات التي قد يتكرر إرسالها، عرّفوا idempotency key وحدود صلاحيته، وللسجلات المعرضة لتعديل متزامن اختبروا optimistic concurrency. **اختبار القبول:** إعادة تشغيل نفس التغيير، واسترداد إسقاط قديم فاتته عملية حذف، وتحديثان متزامنان بنتيجة يمكن للعميل تمييزها.

### 8. P0 قبل الإنتاج · التعافي من فقد البيانات وإدارة الأسرار

الكود يطلب شهادات Identity خارج Development، ويحتوي إعداد التطوير على قيم اتصال محلية. إعداد Kafka المنشور للتطوير يستخدم PLAINTEXT، وواجهة `KafkaOptions` لا تعرض إعدادات TLS/SASL موحدة للـproducer والـconsumers وعميل metadata. لم تظهر إجراءات استعادة مجرّبة تغطي Oracle وKafka ومفاتيح الهوية معًا. ضياع offsets مع استعادة Oracle عند نقطة زمنية مختلفة قد يترك إسقاطات ناقصة رغم عودة الخدمات إلى حالة تشغيل. [شهادات Identity](../../../../backend/Platform/Identity/src/Identity.Api/OpenIdConnect/OpenIdConnectServerExtensions.cs) · [KafkaOptions](../../../../backend/BuildingBlocks/BB.Messaging/KafkaOptions.cs) · [إعداد Kafka المحلي](../../../../backend/docker-compose.kafka.yml)

**ما يُنفّذ:** حدّدوا RPO، أي مقدار البيانات المقبول فقدها، وRTO، أي وقت استعادة الخدمة، لكل من المعاملات والتدقيق والهوية. نفّذوا استعادة منفصلة إلى بيئة فارغة تشمل schema والمفاتيح والـtopics والـoffsets أو خطة إعادة اشتقاقها. قارنوا بيانات المصدر والإسقاط وسجل Audit بعد الاستعادة. جهّزوا هوية تشغيل وأسرارًا مستقلة لكل خدمة وبيئة، وصلاحيات Kafka لكل topic، وتدوير الشهادات مع فترة تداخل. اربطوا SSO وMFA بسياسة المؤسسة؛ خطة الهوية نفسها تؤجل SSO لحين توفر تفاصيل المزوّد. [خطة الهوية](../../../plans/AUTH-PLAN.md)

### 9. P1 · الاختبارات وعقد الإصدار لكل خدمة

توجد اختبارات فعلية للصلاحيات والـAudit والـBFF والرصد والواجهة. في المقابل، اختبارا Sales وInventory المسمّيان IntegrationTests يحتويان على `Test1` فارغ، وتستخدم اختبارات تكامل Audit قاعدة SQLite محلية. نجاحها لا يختبر سلوك Oracle مع Kafka في المسار الكامل أو أثناء failover. كذلك لم يظهر مسار CI يفرض توافق OpenAPI مع عميل الواجهة أو توافق أحداث Kafka قبل النشر المستقل. [Sales integration test](../../backend/Services/Sales/tests/Sales.IntegrationTests/UnitTest1.cs) · [Inventory integration test](../../../../backend/Services/Inventory/tests/Inventory.IntegrationTests/UnitTest1.cs) · [Audit test database](../../../../backend/Platform/Audit/tests/Audit.IntegrationTests/SqliteAuditDatabase.cs) · [توليد عميل الواجهة](../../../../frontend/orval.config.ts)

**ما يُنفّذ:** اختبار من الـBFF إلى Inventory ثم Oracle وKafka وSales وAudit على بنية مؤقتة معزولة، وcontract tests بين ناشر جديد ومستهلك سابق والعكس. اجعلوا CI يبني إصدارًا ثابتًا، ويفحص التبعيات والصورة، ويطبق migrations ويجري smoke test عبر المتصفح بعد النشر. سلّموا مع كل خدمة مالكًا للتشغيل، ولوحة مؤشرات، ودليل تصرف عند توقفها أو تراكم أحداثها.

## كيف نقرر متى نزيد النسخ؟

في إعداد التطوير، لكل topic ثلاثة partitions. على نفس الـtopic والـconsumer group، إضافة نسخة رابعة من المستهلك لا تضيف partition رابعة للعمل عليها. في المقابل، كل نسخة جديدة من API تفتح موارد Oracle وتحمّل نسخة الصلاحيات الكاملة وتشغّل الـworkers المسجلين فيها. ويبدأ عامل احتفاظ Audit مع كل host، وكذلك مراجعة snapshots عند إقلاع AuthZ. لذلك تتغير تكلفة الخلفية أيضًا عندما نزيد عدد نسخ HTTP. [تعريف الـtopics](../../../../backend/docker-compose.kafka.yml) · [AuditRetentionJob](../../../../backend/Platform/Audit/src/Audit.Infrastructure/BackgroundJobs/AuditRetentionJob.cs) · [SnapshotReconciler](../../../../backend/Platform/Authorization/src/AuthZ.Api/Snapshots/SnapshotReconciler.cs)

اختبروا أولًا نسخة ثم نسختين عند نفس الحمل، ثم ارفعوا الحمل تدريجيًا. إذا تشبّع HTTP وظلت Oracle ضمن ميزانيتها، جرّبوا التوسع بناءً على الطلبات الجارية أو زمن الانتظار. إذا نما consumer lag فقيسوا معدل المعالجة وتوزيع المفاتيح على الـpartitions. وإذا استحوذت أعمال الخلفية على الاتصالات أو الذاكرة، افصلوا العامل المعني في deployment مستقل، وحددوا من يتولى أعمال الصيانة الدورية. وثّقوا أعلى حمل حافظ على الأهداف بعد فقد نسخة، وزمن استيعاب الحمل الإضافي مع احتساب إحماء الصلاحيات.

## نتيجة التحقق المحلي

| التشغيل | النتيجة |
|---|---|
| `dotnet test Company.sln --no-restore` | نجح 402 من 404 في التشغيل الكامل. فشل اختبار إلغاء المتصفح واختبار تمرير استجابات 2xx/4xx في Web.Bff.Tests. |
| إعادة تشغيل مجموعة `ProxyErrorTests` منفردة خارج العزل | نجحت الحالات الست ومنها الاختباران. تغيّرت بيئة التشغيل والتوازي معًا، لذلك لا يمكن عزو الفشل الأول إلى سبب واحد. |
| `npm test` للواجهة | نجح 140 اختبارًا في 18 ملفًا بعد تشغيل Vitest بصلاحيات المستخدم العادية. تعذّر تحميل SWC داخل العزل، وظهرت تحذيرات React عن `act(...)` في التشغيل الناجح. |

النتائج تخص الاختبارات الموجودة بتاريخ المراجعة. اختبار حمل متكامل، وتشغيل عدة نسخ فوق Oracle وKafka، وتجربة الاستعادة على بنية ممثلة للإنتاج ما زالت أعمال تحقق مطلوبة.

## ترتيب التنفيذ المقترح

| المرحلة | المسؤول المقترح | ما يُسلّم قبل الانتقال |
|---|---|---|
| أول دورة تطوير | فريق المنصة مع مالكي الهوية والمراسلة | شريحة staging من الواجهة إلى Audit، نسختان من BFF وInventory، قياسات أولية، واختبارات تنافس الـoutbox وتجديد الجلسة وسحب الصلاحية |
| قبل أول pilot مؤسسي | المنصة والتشغيل وDBA والأمن | نشر وتراجع آليان، بروتوكول freshness، أسرار وشهادات وKafka إنتاجية، ونتيجة تمرين فشل واستعادة تقابل RTO/RPO المتفق عليهما |
| قبل توسيع قاعدة المستخدمين | فرق الخدمات والأداء | سجل حمل ممثل يشمل ramp وspike وsoak، قياس p95/p99 ومعدل الخطأ وlag مع نسخة أقل، وضبط التوازي والفهارس والـpartitions وفق عنق الزجاجة المقاس |
| مع كل خدمة جديدة | مالك الخدمة وفريق المنصة | قالب تشغيل واختبار يعيد استخدام ما ثبت في الخدمتين، يتضمن عقد HTTP/events، سياسة التوافق، وفحوص الجاهزية والتنبيهات ودليل الاسترداد |

**معيار نجاح المرحلة الأولى:** مستخدم يسجل الدخول، يكتب تغييرًا في Inventory ويراه في Sales وAudit، أثناء تبديل نسخة من التطبيق. يستطيع الفريق بيان كم استغرقت كل خطوة، وأين انتظر الطلب أو الحدث، وما الذي أُعيد تنفيذه، وكيف تحقق من صحة النتيجة. بعد ذلك يصبح لقرارات مثل زيادة عدد النسخ، فصل الـworkers أو إضافة cache سبب يمكن قياسه.
