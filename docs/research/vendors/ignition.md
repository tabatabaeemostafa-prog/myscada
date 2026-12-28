# بررسی مستقل و مستند Inductive Automation Ignition

## Scope

این گزارش Ignition را به‌عنوان یک پلتفرم صنعتی بررسی می‌کند و الگوهای قابل استفاده برای SCADA برق با هدف فاز اولِ دریافت و ذخیره داده از شبیه‌ساز RTU را استخراج می‌کند. محدوده بررسی شامل جایگاه محصول، معماری استقرار، مقیاس‌پذیری، دسترس‌پذیری بالا، پروتکل‌ها، مدل داده، جمع‌آوری و تاریخچه، alarm/event/audit، کنترل، امنیت، API و الگوهای شبیه‌ساز است.

مبنای اصلی گزارش مستندات رسمی Inductive Automation و راهنمای رسمی Ignition است. ادعاهای فروش یا ظرفیت‌هایی که در مستندات فنی عدد معتبر ندارند، به‌عنوان ظرفیت طراحی تلقی نشده‌اند. این گزارش طراحی نهایی سامانه، برآورد سخت‌افزار، قیمت‌گذاری یا مقایسه تجاری محصولات نیست.

## Verified Findings

### 1. حوزه واقعی محصول و جایگاه

Ignition در مستندات سازنده صراحتاً به‌عنوان **SCADA** معرفی می‌شود. بسته استاندارد SCADA سازنده شامل پلتفرم، Vision، OPC UA با درایورها، Tag Historian، Alarm Notification، Reporting و SQL Bridge است. [1]

Ignition یک پلتفرم ماژولار برای SCADA، alarming، reporting، IIoT و کاربردهای صنعتی است. Historian و alarm capability از طریق ماژول‌ها و سرویس‌های پلتفرم ارائه می‌شوند. [1] [2]

در منابع رسمی بررسی‌شده، Ignition به‌عنوان DCS یا EMS مستقل معرفی نشده است. همچنین مدرکی برای وجود موتور nativeِ state estimation، load-flow، AGC یا قابلیت‌های EMS پیدا نشد. بنابراین برای پروژه برق باید آن را «SCADA با historian، alarm، HMI و extensibility» در نظر گرفت، نه جایگزین مستندشده برای DCS/EMS.

صفحه محصول از عبارت‌هایی مانند «unlimited»، «infinite scalability» و «virtually any PLC» استفاده می‌کند. این‌ها ادعاهای محصول هستند، نه benchmark قابل انتقال به نیاز 500 سایت، 500 دستگاه، 300000 تگ و 50 کاربر همزمان. [1]

### 2. معماری استقرار و مقیاس‌پذیری

الگوی پایه یک Gateway مرکزی است که به PLCها، پایگاه‌داده‌ها و تجهیزات متصل می‌شود و clientها را ارائه می‌کند. Gateway می‌تواند با دو NIC بین شبکه‌ها bridge شود و دسترسی پروژه را بر مبنای role و محل شبکه محدود کند. [3]

در معماری Scale Out، Gatewayهای back-end ارتباط با PLC/device، اجرای Tag و معمولاً ثبت history و alarm را انجام می‌دهند. Gatewayهای front-end clientها را میزبانی می‌کنند. Gateway Network و Remote Tag Provider داده را بین این لایه‌ها منتقل می‌کنند. با افزایش client می‌توان front-end اضافه کرد و با افزایش device می‌توان back-end اضافه کرد. Load balancer برای توزیع clientها در نظر گرفته شده است. [4]

در معماری Enterprise، ماژول Enterprise Administration یک Gateway را Controller و Gatewayهای دیگر را Agent می‌کند. EAM سلامت Agentها را پایش می‌کند، رخدادها را در SQL نگه می‌دارد و می‌تواند resourceهای پروژه را بین Gatewayها همگام کند. [5]

Gateway Network یک کانال داده HTTP با امکان چند stream، proxy، allow-list یا approval، و SSL است. سرویس‌هایی مانند Remote Tag Provider، Remote Historical Provider و Remote Alarming روی آن ساخته می‌شوند. [6]

برای هدف 500 سایت، الگوی قابل استفاده «تقسیم ingestion و presentation» است، نه یک Gateway واحد که هم همه pollها، هم همه sessionها و هم queryهای تاریخی را انجام دهد. با این حال، در مستندات عمومی بررسی‌شده عددی برای حداکثر tag، سایت، device، session، نرخ تغییر یا throughput که مستقیماً این هدف را تأیید کند وجود ندارد. ادعای «میلیون‌ها Tag» و «هزاران تغییر در ثانیه» در صفحه Tags آمده، اما benchmark با شرایط آزمون، سخت‌افزار و نوع Tag ارائه نشده است؛ برای sizing کافی نیست. [7]

### 3. High Availability، redundancy، failover و recovery

Ignition Redundancy یک جفت دو‌گرهی از Gatewayهاست. در صورت خرابی یک سرور، دیگری takeover می‌کند، clientهای متصل به ماشین backup هدایت می‌شوند و logging تاریخی ادامه می‌یابد. [8]

در Scale Out بدون load balancer، مستندات استفاده از backup برای هر Gateway را توصیه می‌کنند. در front-endهای پشت load balancer، خود load balancer توزیع بار را انجام می‌دهد و backup مجزا برای هر front-end الزامی دانسته نشده است؛ یک front-end اضافی می‌تواند برای failover اضافه شود. [8]

Redundancy را می‌توان برای back-endهای ارتباطی در معماری Scale Out به کار برد. معماری رسمی همچنین redundancy را برای Hub و هر Spoke قابل طرح می‌داند. [8]

مستندات از seamless transition و ادامه ثبت history صحبت می‌کنند، اما برای پروژه برق باید recovery را جداگانه آزمون کرد: رفتار commandهای در حال اجرا، duplicate write، ترتیب timestampهای RTU، reconnect protocol، split-brain، بازیابی broker/database و حفظ وضعیت alarm در هر failure domain در صفحات بررسی‌شده عدد یا runbook کامل ندارد.

### 4. پروتکل‌ها و اتصال به RTU/device

**OPC UA:** OPC UA استاندارد دسترسی اصلی Ignition است و ماژول OPC UA می‌تواند هم client و هم server باشد. درایورهای built-in برای اتصال به PLCها در همین ماژول ارائه می‌شوند. [9]

**DNP3:** درایور رسمی DNP3 برای outstationها، event-based polling، unsolicited messaging و explicit read را پشتیبانی می‌کند. درایور Legacy فقط unsolicited و explicit read دارد و deprecated/no longer supported اعلام شده است. [10]

**IEC 61850:** درایور رسمی IEC 61850 با MMS برای deviceهای سازگار وجود دارد و روی Windows و Linux x64 عرضه شده است. [10]

**MQTT/Sparkplug:** معماری رسمی IIoT از MQTT Transmission یا Ignition Edge MQTT در edge، broker و MQTT Engine در Gateway مرکزی استفاده می‌کند. MQTT Engine داده منتشرشده را subscribe می‌کند و داده به Tag، historian و clientهای Ignition وارد می‌شود. Broker می‌تواند on-premises، cloud یا hybrid باشد. [11]

**IEC 60870-5-101 و IEC 60870-5-104:** این دو پروتکل در فهرست رسمی Driver Modules بررسی‌شده نیستند؛ فهرست رسمی DNP3 و IEC 61850 را دارد اما 101/104 را ندارد. در انجمن رسمی Ignition نیز پاسخ منتشرشده‌ای وجود دارد که نبود پشتیبانی native برای IEC 60870 را بیان می‌کند. [10] [12] برای استفاده از این پروتکل‌ها باید یک gateway/converter یا ماژول third-party که در آزمون پذیرش پروژه تأیید شده باشد در نظر گرفته شود. مشخصات عملکرد، امنیت و پشتیبانی آن در این گزارش قابل تأیید نیست.

**الگوی فاز اول:** برای شبیه‌ساز RTU، مسیر کم‌ریسک می‌تواند OPC UA Server یا DNP3 outstation شبیه‌ساز به یک Ignition Gateway باشد. برای تست معماری توزیع‌شده، شبیه‌ساز می‌تواند از طریق MQTT/Sparkplug به broker و سپس MQTT Engine وصل شود. انتخاب نهایی به این بستگی دارد که هدف فاز اول اعتبارسنجی protocol adapter است یا اعتبارسنجی ingestion و historian.

### 5. مدل داده، tag/device/asset و کیفیت

Tag در Ignition یک نقطه داده با مقدار static یا dynamic است که می‌تواند از OPC address، expression یا SQL query بیاید. Tag model بین screen، transaction و realtime control مشترک است. [7]

Tag Provider دو نوع اصلی دارد: Internal و Remote. Remote Tag Provider برای اشتراک Tagهای Gateway دیگر استفاده می‌شود. UDTها نوع داده پارامتری و قابل‌توسعه برای ساخت instanceهای تکرارشونده هستند. [7]

Tag name می‌تواند از آدرس protocol مستقل باشد و hierarchy/folder برای سازمان‌دهی توصیه شده است. این indirection برای مدل‌سازی site/device/feeder/point مفید است، اما UDT و naming convention به‌تنهایی asset registry، topology برق یا ontology استاندارد ایجاد نمی‌کنند. [7]

در صفحات فنی بررسی‌شده، Tag کیفیت و timestamp جاری دارد و diagnostics آن‌ها قابل مشاهده است. Historian نیز quality، value و timestamp را ذخیره می‌کند. برای طراحی برق باید quality code را بخشی از قرارداد داده در نظر گرفت و آن را از مقدار عددی جدا نگه داشت.

Ignition از Tag و UDT به‌عنوان مدل عملیاتی استفاده می‌کند، نه یک مدل asset/device مستقل شبیه CMDB. برای 500 سایت، metadataهایی مانند site_id، device_id، protocol endpoint، logical address، command class و retention باید صریحاً در convention یا لایه metadata پروژه تعریف شوند.

### 6. جمع‌آوری، buffering، timestamp و ذخیره‌سازی تاریخی

Historian زمان ذخیره‌سازی را با sample mode، timer و deadband ارزیابی می‌کند. حالت‌های Periodic/Tag Group و On Change وجود دارند؛ On Change timerی دارد که برای مقدار ثابت نیز نمونه دوره‌ای ایجاد کند. حداقل/حداکثر زمان نمونه و deadband بر ذخیره‌شدن اثر می‌گذارند. [13]

رکورد تاریخی شامل value، quality و timestamp با دقت millisecond است. اینکه رکورد ذخیره شود به sample mode، deadband و min/max time بستگی دارد. [13]

برای SQL historian و Internal Historian، Store and Forward داده را هنگام قطعی موقت database در صف نگه می‌دارد. معماری آن memory buffer، disk store و quarantine دارد؛ رکورد ناموفق پس از retry می‌تواند در quarantine بماند. Core Historian جدید با write-ahead log روی disk کار می‌کند و از Store and Forward استفاده نمی‌کند. [13]

Historian برای query، time alignment، interpolation، deduplication و aggregation ابزار داخلی دارد. این قابلیت‌ها، همراه با tag history binding و scripting API، الگوی قابل استفاده‌ای برای جداکردن write path از query path است. [13]

برای پروژه، timestamp منبع RTU و timestamp دریافت Gateway باید در مدل ingestion قابل تشخیص باشند. مستندات Historian وجود timestamp را تأیید می‌کنند، اما در صفحات بررسی‌شده جزئیات رفتار هر protocol driver درباره source timestamp، clock quality، time synchronization و out-of-order replay برای IEC 101/104 یا شبیه‌ساز مشخص نشده است.

### 7. Alarm، event و audit trail

Alarm Journal به‌طور پیش‌فرض در حافظه نگه‌داری محدود دارد. با Alarm Journal Profile می‌توان source، timestamp، داده مرتبط و مقدار propertyهای alarm در زمان رخداد را در SQL، Gateway دیگر یا storage داخلی ثبت کرد. Journalها filter و data pruning دارند و remote journal از Gateway Network استفاده می‌کند. Store and Forward برای ارسال remote یا database قابل فعال‌سازی است. [14]

Alarm Notification Pipeline منطق ارسال notification را کنترل می‌کند. مستندات رسمی برای pipeline، profile و journal وجود دارند، اما alarm semantics آن باید در پروژه برق به‌صورت جداگانه برای active/clear/ack/shelve، priority، suppression و flood policy آزموده شود. [15]

Audit Profile فعالیت‌های مشخصی مانند Tag write و authentication را در جدول SQL ثبت می‌کند. امکان storage داخلی و ارسال به audit log یک Gateway دوردست وجود دارد. Retention قابل تنظیم است و مقدار پیش‌فرض مستندشده برای profile پایگاه‌داده 90 روز است. [16]

برای audit قابل اتکا، ثبت actor، identity، role، source client، command intent، نتیجه write، زمان درخواست و زمان تأیید RTU باید در تست پذیرش کنترل شود. مستندات کلی Tag write auditing را تأیید می‌کنند، اما الگوی کامل two-person approval یا چهارچشمی برای فرمان‌های حساس در منابع بررسی‌شده تأیید نشد.

### 8. کنترل real-time و مدیریت command/write

Ignition برای نمایش و کنترل supervisory از Tag binding و scripting استفاده می‌کند. صفحه SCADA سازنده کنترل start/stop و پایش چند نقطه را به‌عنوان کاربرد HMI معرفی می‌کند. [1]

Scripting با Python و system functions در component، Tag، alarm، report، client/session و Gateway scope قابل استفاده است. Script builder نیز برای عملیات‌هایی مانند set کردن Tag وجود دارد. [17]

این الگو برای command orchestration، interlockهای سطح HMI، validation و ثبت audit قابل استفاده است، اما deterministic protection و interlocking بحرانی نباید به SCADA/Gateway واگذار شود؛ منابع بررسی‌شده Ignition را PLC/RTU protection relay یا safety controller معرفی نمی‌کنند.

برای command/write باید یک لایه صریح بسازید که شامل permission، انتخاب site/device، validation، select-before-operate در صورت نیاز protocol، timeout، retry policy، correlation id، نتیجه device و audit باشد. وجود API نوشتن Tag به‌تنهایی تضمین نمی‌کند command برق safe یا idempotent باشد.

### 9. امنیت، RBAC و تفکیک سطح دسترسی

Ignition دو راهبرد authentication دارد: Classic و Identity Provider. Classic از User Source داخلی یا SQL و Active Directory پشتیبانی می‌کند. Identity Provider با OpenID Connect و SAML کار می‌کند و Security Level و attribute mapping برای نگاشت دسترسی دارد؛ Ignition می‌تواند در سیستم‌های isolated به‌عنوان IdP عمل کند. [18]

در Gateway، دسترسی به Config، Status و Designer با Security Level محدود می‌شود. پروژه می‌تواند دسترسی را بر اساس role و network zone محدود کند. Gateway Network نیز SSL، certificate approval، connection policy و zone/service security دارد. [3] [6] [18]

برای 50 کاربر همزمان، عدد کاربر همزمان با ظرفیت license یا benchmark مستندات بررسی‌شده تأیید نشده است. باید session count، query rate، alarm rate و command concurrency با workload واقعی آزموده شوند.

الگوی مناسب برای SCADA برق تفکیک نقش‌های viewer، operator، supervisor، engineer، security administrator و system administrator است. این roleها باید در سطح project، site، device و command class اعمال شوند. مستندات generic security level را تأیید می‌کنند، اما matrix مجوز خاص برق را ارائه نمی‌کنند.

### 10. API، SDK، extensibility و simulator/integration patterns

Ignition ماژولار است و عملکرد آن با moduleها گسترش می‌یابد. Scripting API برای historian، tag، alarm، database و lifecycle eventها وجود دارد. Python scripting با Java تعامل دارد و system functions برای عملیات رایج ارائه می‌کند. [17]

برای integration، سه مسیر مستندشده قابل استفاده‌اند: OPC UA client/server، Gateway Network/Remote Tag Provider، و MQTT Engine/Transmission. Historian نیز از binding، report data و scripting query پشتیبانی می‌کند. [9] [6] [11] [13]

درایورهای رسمی در قالب OPC UA Driver Modules ارائه می‌شوند. فهرست رسمی extension point کامل SDK را در صفحه driverها توضیح نمی‌دهد؛ بنابراین ساخت native driver یا ماژول Java باید بر اساس مستندات SDK همان نسخه و آزمون lifecycle/deployment بررسی شود، نه بر اساس وجود Python scripting.

برای simulator می‌توان از یکی از این الگوها استفاده کرد:

- OPC UA simulator برای تست browse، subscription، quality، timestamp و write.
- DNP3 outstation simulator برای تست event polling، unsolicited و explicit read.
- MQTT/Sparkplug publisher برای تست broker، reconnect، discovery، edge buffering و central ingestion.
- شبیه‌ساز ساده Tag/Memory برای تست historian، alarm، audit و UI بدون وابستگی protocol.

## Architecture Lessons

1. **Ingestion را از presentation جدا کنید.** Back-end Gatewayها باید مسئول ارتباط device، Tag execution، alarm و history باشند. Front-end Gatewayها client و query را سرویس دهند. این الگو هم failure domain را کوچک می‌کند و هم scale-out را روشن می‌سازد. [4]

2. **برای چند سایت، edge یا spoke محلی را در نظر بگیرید.** Hub-and-spoke و MQTT امکان دارند ارتباط و buffering نزدیک سایت بماند و Gateway مرکزی فقط داده normalized و مورد نیاز را دریافت کند. این الگو برای قطع WAN مناسب‌تر از polling مستقیم همه RTUها از یک مرکز است. [8] [11]

3. **Tag را از asset registry جدا کنید.** Tag/UDT برای acquisition و binding مفید است. Site، substation، feeder، bay، RTU، point address، command class و مالکیت داده به metadata و شناسه پایدار جدا نیاز دارند.

4. **کیفیت و زمان را هم‌سطح value نگه دارید.** هر point باید value، quality، source timestamp، receive timestamp و وضعیت stale/communication را قابل ردیابی کند. Historian کیفیت و timestamp را ثبت می‌کند، اما قرارداد source-time و clock synchronization باید در ingestion مشخص شود. [13]

5. **write path را مستقل از read path طراحی کنید.** query تاریخی نباید command path را کند کند. کنترل باید با permission، validation، interlock، timeout، نتیجه و audit correlation اجرا شود.

6. **Store and Forward را برای outage آزمایش کنید.** صف memory، disk، retry و quarantine الگوی خوبی برای حفاظت از داده است، اما باید ظرفیت دیسک، رشد backlog، ترتیب داده و رفتار recovery با نرخ واقعی پروژه اندازه‌گیری شود. [13]

7. **HA را برای failure domain واقعی بسازید.** Gateway pair به‌تنهایی database، broker، WAN، time source، load balancer و protocol endpoint را redundant نمی‌کند. برای هر لایه runbook و test matrix جدا لازم است. [8]

8. **MQTT را transport distribution بدانید، نه جایگزین semantics برق.** MQTT/Sparkplug برای اتصال تعداد زیاد edge و عبور از WAN مفید است؛ مدل command، quality، time, alarm و security برق باید در قرارداد topic/payload و لایه application صریح شود. [11]

9. **از ادعای «unlimited» برای sizing استفاده نکنید.** معیار پروژه باید benchmark کنترل‌شده بر اساس نرخ تغییر، scan/subscription، historian write rate، alarm rate، query shape و تعداد session باشد. [1] [7]

### ویژگی‌هایی که نباید بدون تغییر تقلید شوند

- تکیه بر نام‌گذاری پوشه‌ای Tag به‌عنوان مدل کامل asset و topology.
- فرض اینکه redundancy دو Gateway تمام failureها را پوشش می‌دهد.
- استفاده از scripting/HMI به‌عنوان محل protection یا interlock بحرانی.
- استفاده از یک historian و database مشترک بدون partition، retention و back-pressure مشخص.
- فرض اینکه وجود DNP3/OPC UA/IEC 61850 به معنای وجود IEC 101/104 است.
- انتقال مستقیم command از UI به Tag بدون approval، validation، idempotency و audit.
- اتکا به claims بازاریابی مانند unlimited یا infinite scalability بدون تست بار.

## Risks/Unknowns

- ظرفیت عددی معتبر برای 500 سایت، 500 device، 300000 tag و 50 concurrent user در منابع رسمی بررسی‌شده ارائه نشده است.
- زمان failover، RTO/RPO، رفتار split-brain، quorum و سناریوی recovery database/broker در صفحات عمومی بررسی‌شده به‌صورت عددی یا runbook کامل مشخص نیست.
- پشتیبانی native برای IEC 60870-5-101 و IEC 60870-5-104 در فهرست رسمی درایورها دیده نشد. راهکار third-party یا converter باید جداگانه از نظر licensing، security، source timestamp، command semantics و support اعتبارسنجی شود. [10] [12]
- جزئیات source timestamp و time-quality هر driver و رفتار out-of-order در recovery نیازمند تست با شبیه‌ساز RTU است.
- مستندات عمومی مدل asset مستقل و power-system topology را تأیید نمی‌کنند.
- کنترل supervisory و Tag write مستند است، اما تضمین deterministic control، select-before-operate مخصوص IEC 101/104، دو مرحله‌ای بودن فرمان یا two-person approval برای نیاز پروژه تأیید نشده است.
- نرخ قابل تحمل alarm event، historian write، MQTT message و query همزمان به نسخه، moduleها، database، topology و سخت‌افزار وابسته است و بدون benchmark قابل نتیجه‌گیری نیست.
- فهرست عمومی driverها وجود DNP3، IEC 61850، OPC UA و چند driver صنعتی را نشان می‌دهد؛ coverage دقیق object/group/class، time sync، secure authentication و corner caseهای هر driver باید در FAT بررسی شود.

## Sources

[1]: https://inductiveautomation.com/scada-software "Ignition SCADA Software"
[2]: https://inductiveautomation.com/ignition/platform "Ignition Universal Platform"
[3]: https://www.docs.inductiveautomation.com/docs/8.1/system-architectures/basic-architecture "Basic Architecture - Ignition User Manual"
[4]: https://www.docs.inductiveautomation.com/docs/8.1/system-architectures/scale-out-architecture "Scale Out Architecture - Ignition User Manual"
[5]: https://www.docs.inductiveautomation.com/docs/8.1/system-architectures/enterprise-architecture "Enterprise Architecture - Ignition User Manual"
[6]: https://www.docs.inductiveautomation.com/docs/8.1/platform/gateway-network "Gateway Network - Ignition User Manual"
[7]: https://www.docs.inductiveautomation.com/docs/8.1/platform/tags "Tags - Ignition User Manual"
[8]: https://www.docs.inductiveautomation.com/docs/8.1/system-architectures/redundancy-architecture "Redundancy Architecture - Ignition User Manual"
[9]: https://inductiveautomation.com/ignition/modules/ignition-opc-ua "Ignition OPC UA Module"
[10]: https://www.docs.inductiveautomation.com/docs/8.3/getting-started/modules-overview/core-modules/opc-ua-module/driver-modules "Driver Modules - Ignition User Manual"
[11]: https://www.docs.inductiveautomation.com/docs/8.3/system-architectures/iiot-architecture "IIoT Architecture - Ignition User Manual"
[12]: https://forum.inductiveautomation.com/t/ignition-driver-for-iec-60870-5-104-iec-60870-5-101-and-iec-61850/60775 "Ignition Driver for IEC 60870-5-104, IEC 60870-5-101 and IEC 61850 - Ignition Forum"
[13]: https://www.docs.inductiveautomation.com/docs/8.3/ignition-modules/tag-historian "Historian - Ignition User Manual"
[14]: https://www.docs.inductiveautomation.com/docs/8.1/platform/alarming/alarm-journal "Alarm Journal - Ignition User Manual"
[15]: https://www.docs.inductiveautomation.com/docs/8.1/ignition-modules/alarm-notification/alarm-notification-pipelines "Alarm Notification Pipelines - Ignition User Manual"
[16]: https://www.docs.inductiveautomation.com/docs/8.1/platform/audit-log-and-profiles "Audit Log and Profiles - Ignition User Manual"
[17]: https://www.docs.inductiveautomation.com/docs/8.1/platform/scripting "Scripting - Ignition User Manual"
[18]: https://www.docs.inductiveautomation.com/docs/8.1/platform/security "Security - Ignition User Manual"
