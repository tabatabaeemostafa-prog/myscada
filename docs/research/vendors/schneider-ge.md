# Schneider Electric EcoStruxure Geo SCADA Expert و GE Vernova utility SCADA offerings

## Scope

این گزارش دو خانواده محصول را به‌صورت مستقل بررسی می‌کند. **EcoStruxure Geo SCADA Expert** محصول Schneider Electric برای telemetry و SCADA راه‌دور است؛ خود سازنده آن را یک نرم‌افزار «open, flexible and scalable» برای telemetry و remote SCADA معرفی می‌کند و نام پیشین آن ClearSCADA بوده است. [1]

در سمت GE Vernova، «utility SCADA» یک محصول واحد نیست. این بررسی سه جزء مستند را از هم جدا نگه می‌دارد: **Proficy Electric Utility SCADA/iPower** که روی iFIX یا CIMPLICITY سوار می‌شود؛ **Proficy Historian** برای ذخیره و بازیابی تاریخچه؛ و **Advanced Automation Applications/GPG** برای gateway، اتوماسیون و HMI برق در substation و plant. GE Vernova همچنین GridOS/ADMS و EMS دارد، اما آن‌ها در این گزارش به‌عنوان SCADA پایه تلقی نشده‌اند. صفحه رسمی GE، iPower را افزونه‌ای برای عملیات اتاق کنترل برق معرفی می‌کند و Historian را محصول جداگانه‌ای برای داده تاریخی می‌داند. [2] [3]

هدف این بررسی استخراج الگو برای سامانه‌ای با 500 سایت، 500 دستگاه، حداکثر 300000 tag و 50 کاربر همزمان است که در فاز اول از RTU شبیه‌سازی‌شده داده می‌گیرد و آن را ذخیره می‌کند. این گزارش طراحی نهایی، sizing نهایی، قیمت‌گذاری و رتبه‌بندی تجاری ارائه نمی‌کند.

## Verified Findings

### 1. جایگاه محصول و مرزبندی SCADA، DCS، EMS و Historian

**Geo SCADA Expert:** جایگاه رسمی محصول SCADA تله‌متری و عملیات دارایی‌های جغرافیایی‌پراکنده است، نه DCS یا EMS. محصول server، client/HMI، درایورهای ارتباطی، alarm/event، trend و کنترل supervisory را در یک پلتفرم جمع می‌کند. [1] فهرست رسمی interfaceها وجود client/server برای پروتکل‌های متعدد و اتصال به historianهای بیرونی را نشان می‌دهد. [4]

**GE Vernova Proficy/iPower:** iPower لایه utility-operation را به Proficy iFIX/CIMPLICITY اضافه می‌کند. قابلیت‌های اعلام‌شده شامل real-time communication، نمایش one-line، alarm/event و supervisory control است. [2] این لایه SCADA/HMI است، نه جایگزین خودکار EMS یا DMS.

**GE Vernova Proficy Historian:** Historian یک محصول ثبت و تحلیل داده تاریخی است. سازنده ذخیره process، equipment، alarm و event data و اتصال به HMI/SCADA را توصیف می‌کند. [3] بنابراین برای معماری هدف، Historian باید از مسیر real-time SCADA و از منطق کنترل جدا دیده شود.

**GE Vernova GPG/AAA:** سند رسمی AAA یک پلتفرم gateway/HMI و اتوماسیون توزیع‌شده را توصیف می‌کند که از 1 تا بیش از 1000 IED را هدف می‌گیرد و می‌تواند communication concentrator، HMI، event recorder و data collector باشد. این بخش با iPower/Proficy Historian هم‌معنا نیست و نباید ظرفیت‌های آن به کل portfolio تعمیم داده شود. [7]

### 2. معماری استقرار و مقیاس‌پذیری

**Geo SCADA Expert:** مستندات رسمی installation روی server requirements، recommended server configurations، جداسازی database روی دیسک‌های فیزیکی، SSD برای historic و Event Journal و جداسازی log partition تأکید می‌کنند. [5] این الگو نشان می‌دهد database، تاریخچه، event journal و log باید از ابتدا ظرفیت‌گذاری و I/O آن‌ها جدا بررسی شود. صفحه رسمی محصول معماری را open و scalable می‌خواند، اما عدد معتبر عمومی برای 300000 tag یا 500 site منتشر نکرده است. [1]

Geo SCADA از client/server و server-side protocol drivers پشتیبانی می‌کند. فهرست رسمی، server و client بودن بعضی interfaceها را مشخص می‌کند و برای MQTT، OPC UA، SQL و historian interface مسیر اتصال ارائه می‌دهد. [4]

**Proficy/iPower:** GE Vernova صریحاً دو شکل deployment را ذکر می‌کند: standalone SCADA با server و client روی یک رایانه، و معماری client-server توزیع‌شده روی چند سیستم. همان صفحه از multiple/redundant servers، automatic failover، LAN/WAN، remote clients و web access نام می‌برد. [2] این الگو برای جداسازی acquisition، services، HMI و clients قابل استفاده است.

**GPG/AAA:** سند AAA معماری distributed و scalable با IED، شبکه، یک یا چند HMI و لینک‌های remote را توصیف می‌کند. برای GPG، تعداد نقاط «بیش از 200000» و تعداد HMI client «تا 50» به‌عنوان tested و تعداد IED «بیش از 1000» در جدول همان سند آمده است. [7] این اعداد فقط به همان GPG/HMI configuration و شرایط آزمون مربوط‌اند؛ برای iPower، Proficy یا کل GE Vernova SCADA به‌عنوان guarantee قابل تعمیم نیستند.

### 3. High Availability، redundancy، failover و recovery

**Geo SCADA Expert:** در منابع عمومی بررسی‌شده، Schneider بر server configuration، database rollback در ارتقاهای نسخه‌های جدید و الزامات دیسک/عملکرد تأکید دارد. release notes، database rollback را برای redundancy و resilience هنگام upgrade ذکر می‌کند. [6] جزئیات عمومی کافی درباره topology دقیق active/standby، معیار failover، RPO/RTO، split-brain protection یا رفتار هر driver هنگام قطع ارتباط منتشر نشده است؛ این موارد باید در مستندات licensed و FAT فروشنده آزمون شوند.

**Proficy/iPower:** صفحه رسمی iPower وجود multiple and redundant servers و automatic failover را اعلام می‌کند. [2] **Proficy Historian** نیز collector redundancy، automatic failover و store-and-forward را جزو قابلیت‌های خود می‌داند. [3] این دو ادعا لایه‌های متفاوتی دارند: failover SCADA server الزاماً به معنی حفظ بی‌فقدان همه sampleها در Historian نیست.

**GPG/AAA:** سند AAA برای redundancy حالت‌های «Hot-Hot» و «Hot-standby (Zero lost)» را ذکر می‌کند. [7] عبارت «Zero lost» ادعای سند محصول است و باید در acceptance test با قطع شبکه، قطع process، restart و زمان‌بندی eventها به‌صورت مستقل اثبات شود.

### 4. پروتکل‌ها و اتصال

**Geo SCADA Expert:** فهرست رسمی این موارد را ثبت می‌کند:

- DNP3 Level 4 به‌صورت client driver و server و DNP3 Secure Authentication V2؛
- IEC 60870-5 با 101 و 104 به‌صورت client driver و server؛
- MQTT JSON A از نسخه 2019، MQTT Sparkplug B v2/v3 در releaseهای مشخص، و MQTT Text/JSON در 2023؛
- OPC UA client از 2021 و OPC UA server از 2022؛
- OPC DA، OPC AE، OPC HDA، ODBC SQL، SOAP و interfaceهای historian. [4]

این فهرست برای فاز RTU simulator مهم است: شبیه‌ساز باید حداقل یکی از IEC 60870-5-104، DNP3 یا OPC UA را با timestamp و quality واقعی تولید کند. MQTT برای event/telemetry مبتنی بر broker مناسب است، اما جایگزین native semantics و control behavior پروتکل‌های utility فرض نشود.

Releaseهای اخیر Schneider، TLS/DTLS encryption و authentication را برای DNP3، Modbus و IEC 60870، و همچنین Sparkplug historian publisher و گسترش timestamp/data quality در MQTT/JSON ذکر می‌کنند. [6]

**GE Vernova iPower/Proficy:** صفحه رسمی iPower پشتیبانی از DNP3، IEC 60870-5-101، IEC 60870-5-104، ICCP، IEC 61850، OPC، OPC UA، MQTT، SQL و ODBC را فهرست می‌کند. [2] مستندات عمومی MQTT Client، deployment architecture، configuration و بخش OPC UA را جداگانه ارائه می‌کند. [8]

**GE Vernova GPG/AAA:** سند رسمی GPG، IEC 60870-5-101/104 server/client، DNP3 Master/Slave RTU و TCP، OPC DA/AE server/client و OPC UA را ذکر می‌کند. همچنین Modbus، IEC 61850، SNMP، C37.118 و سایر درایورها را فهرست می‌کند. [7]

برای هر دو خانواده، وجود نام پروتکل در بروشور به‌تنهایی جزئیات version، conformance، secure authentication، unsolicited mode، command select-before-operate، time-tagging و recovery sequence را اثبات نمی‌کند. این موارد باید در protocol conformance و تست شبیه‌ساز جداگانه کنترل شوند.

### 5. مدل داده، tag/device/asset و کیفیت داده

**Geo SCADA Expert:** فهرست interface رسمی از database و point-oriented integration حکایت دارد، اما در منابع عمومی بررسی‌شده، schema کامل asset/device/tag، inheritance، naming governance، واحد مهندسی و مدل کیفیت داده به‌صورت یک architecture guide عمومی منتشر نشده است. release notes برای MQTT/JSON از timestamp و data qualities پشتیبانی می‌کنند. [4] [6]

**iPower/Proficy:** GE Vernova از structured databases، templates، reusable objects و automated configuration tools برای افزودن device و one-line نام می‌برد. [2] این الگو برای 500 سایت و 500 دستگاه به‌صورت template-driven provisioning مناسب است. با این حال، public page مدل canonical asset، semantics نام‌گذاری، کیفیت tag و mapping بین device/point/equipment را کامل تعریف نمی‌کند.

**GPG/AAA:** سند AAA برای monitoring IED و points و template screen صحبت می‌کند، اما مدل داده canonical بین IED، signal، asset و historian را شرح نمی‌دهد. [7]

در معماری هدف باید کیفیت را فیلد مستقل هر sample نگه داشت: good/bad/uncertain، communication loss، substituted، out-of-range و stale. این توصیه معماری است، نه claim قابلیت آماده محصول.

### 6. جمع‌آوری، buffering، timestamp و ذخیره‌سازی تاریخی

**Geo SCADA Expert:** Schneider استفاده از SSD برای historic و Event Journal و جداسازی storage را توصیه می‌کند. [5] فهرست رسمی امکان اتصال OPC HDA، AVEVA PI/AVEVA Data Hub، Wonderware Historian، SQL و ODBC را ثبت می‌کند. [4] release notes از timestamp و quality در MQTT/JSON و historian feedهای جدید می‌گویند. [6] جزئیات عمومی کامل درباره store-and-forward در همه درایورها، retention policy، compression، backfill ordering و source-vs-server timestamp ارائه نشده است.

**Proficy Historian:** GE Vernova high-speed collectors، store-and-forward، redundancy، compression، on-premises/cloud/hybrid deployment و REST APIs را مستند می‌کند. همچنین Historian می‌تواند process، equipment، alarm و event data را از HMI/SCADA دریافت کند. [3] این قابلیت‌ها برای جداکردن write path تاریخچه از HMI و برای recovery پس از قطع link الگوی مناسبی هستند.

**GPG/AAA:** GPG historic data retrieval برای events، metering و oscillography و historian data export به CSV و database files را فهرست می‌کند. [7]

در فاز اول، RTU simulator باید source timestamp و receive timestamp را هم‌زمان ارسال یا قابل بازسازی کند. ذخیره‌سازی باید raw sample، quality، source time، ingest time، sequence و reason-for-change را از مقدار نمایشی operator جدا کند.

### 7. Alarm، event و audit trail

**Geo SCADA Expert:** وجود Event Journal در performance guide و وجود alarm/event capability در محصول رسمی قابل تأیید است. [5] [1] release notes از alarm persistence، alarm suppression extensions و historian/event improvements در نسخه‌های مختلف نام می‌برد. [6] جزئیات عمومی کامل درباره audit trail تغییر configuration، login، command و acknowledgement در منابعی که بررسی شد ارائه نشده است.

**iPower:** GE Vernova قابلیت prioritized alarms، operational events، sequence of events، momentary change detection، shelving، enable/disable، threshold changes، off-normal displays و operator notes را صریحاً ذکر می‌کند. [2] همچنین control fail alarms و ثبت تغییرات مجاز با electronic signatures را اعلام می‌کند. [2]

**GPG/AAA:** جدول قابلیت‌های GPG شامل alarm management، alarm groups، priority groups، event/alarm filters و historian events/measures است. [7]

برای سامانه هدف، alarm state و event journal باید append-only و قابل جست‌وجو باشند. Audit command باید user، role، target، old/new value، reason، select/execute result، source time و server time را نگه دارد. این مدل پیشنهادی است و از ادعای وجود تمام این فیلدها در هر محصول جداست.

### 8. کنترل real-time و command/write

**Geo SCADA Expert:** ماهیت SCADA و وجود driverهای دوطرفه/server و client برای DNP3 و IEC 60870 در فهرست رسمی، مسیر command/write را تأیید می‌کند. [4] اما public material بررسی‌شده جزئیات کامل interlock، select-before-operate، command timeout، cancellation، feedback verification و command audit را برای Geo SCADA ارائه نکرد.

**iPower:** GE Vernova صریحاً select-before-operate، interlocks، lockouts، simultaneous control lockout، control/information tagging، control timeout، control fail alarm، authorization و electronic signatures را مستند می‌کند. [2] این‌ها الگوهای مهمی برای جلوگیری از write ناخواسته هستند.

**GPG/AAA:** GPG قابلیت interlocking، command execution و operator dialog با تأیید «Yes» را فهرست می‌کند. [7]

در فاز simulator، command باید state machine داشته باشد: درخواست، authorization، select، execute، timeout، feedback و نتیجه نهایی. write مستقیم از UI به driver بدون ثبت رویداد و بدون feedback verification نباید الگو قرار گیرد.

### 9. امنیت، RBAC و تفکیک دسترسی

**Geo SCADA Expert:** release notes رسمی از SSO با AVEVA Identity Management و Two Factor Authentication برای ViewX و Management tools در نسخه 2023، و TLS/DTLS برای برخی پروتکل‌ها در نسخه 2025 خبر می‌دهند. [6] محصول همچنین networking security برای client/server را در release history مطرح می‌کند. [6] public references جزئیات کامل role matrix، least privilege، domain integration، certificate lifecycle و separation بین engineering و operator را مشخص نمی‌کنند.

**iPower/Proficy:** iPower authorization requirements، control tagging و electronic signatures را برای عملیات برق اعلام می‌کند. [2] GE Vernova برای Proficy Authentication مستندات جداگانه و برای Configuration Hub و MQTT Client documentation portal ارائه می‌کند. [8] سطح دقیق RBAC بین iFIX، CIMPLICITY، iPower و Historian باید با نسخه و license انتخابی بررسی شود.

**GPG/AAA:** GPG «10 groups» و rights قابل پیکربندی برای user را ذکر می‌کند و حقوقی برای navigation، operation، user administration، program exit و settings معرفی می‌کند. [7]

برای 50 کاربر همزمان، RBAC باید در سطح site، device، point و action قابل اعمال باشد. دسترسی read، acknowledge، operate، engineer و administer باید جدا باشند. این الزام معماری هدف است؛ ظرفیت 50 کاربر برای Geo SCADA یا iPower به‌صورت عمومی تأیید نشده است.

### 10. API، SDK، extensibility و simulator/integration patterns

**Geo SCADA Expert:** فهرست رسمی .NET API، SOAP، ODBC/OLEDB، SQL، OPC UA و OPC DA/HDA را ثبت می‌کند. [4] release history از Python runtime و JavaScript/VBScript برای extension و scripting در نسخه‌های جدید خبر می‌دهد. [6] این‌ها راه‌های integration را نشان می‌دهند، اما performance contract، thread safety، version compatibility و API governance باید از documentation همان release استخراج شود.

**GE Vernova:** Proficy Historian REST APIs و open interfaces را معرفی می‌کند. [3] صفحه documentation، Proficy Authentication، Configuration Hub، MQTT Client، Historian، iFIX، CIMPLICITY و iPower documentation را به‌عنوان اجزای جدا فهرست می‌کند. [8] این تفکیک نشان می‌دهد integration باید با boundary رسمی هر component انجام شود، نه با دسترسی مستقیم به database داخلی.

**Simulator pattern قابل استفاده:** ابتدا یک RTU simulator deterministic برای IEC 104 یا DNP3 بسازید؛ برای هر point value، quality، source timestamp، sequence و command feedback تولید کند؛ سپس همان stream را از یک adapter به canonical model و از آن به historian/SQL منتقل کنید. OPC UA و MQTT را در مرحله بعد برای interoperability و broker-based ingestion اضافه کنید. این پیشنهاد معماری است و کد تولیدی در این گزارش وجود ندارد.

## Architecture Lessons

1. **SCADA real-time را از historian جدا کنید.** الگوی Geo SCADA با historic/Event Journal و الگوی GE با Proficy Historian نشان می‌دهد acquisition و operator control نباید برای queryهای سنگین تاریخی متوقف شوند. [5] [3]
2. **از ابتدا deployment چندلایه در نظر بگیرید.** برای 500 سایت، acquisition/protocol services، real-time database، HMI/API، historian و identity را از هم جدا و امکان redundant pair برای لایه‌های حساس تعریف کنید. وجود client-server، multi-server و failover در iPower این الگو را پشتیبانی می‌کند. [2]
3. **canonical model را مستقل از protocol نگه دارید.** IEC 101/104، DNP3، OPC UA و MQTT را به adapter تبدیل کنید؛ device، asset، point، command و quality را در مدل داخلی یکسان کنید. فهرست چندپروتکلی هر دو سازنده ارزش adapter boundary را نشان می‌دهد. [4] [2]
4. **کیفیت و زمان را first-class data کنید.** source timestamp، ingest timestamp، quality، stale، substituted و communication state باید از مقدار جدا ذخیره شوند. release notes Schneider صریحاً به timestamp و quality در MQTT/JSON اشاره می‌کند. [6]
5. **کنترل را stateful و fail-safe کنید.** select-before-operate، interlock، lockout، authorization، timeout و feedback verification از iPower و GPG الگوهای قابل استفاده‌اند. [2] [7]
6. **برای تاریخچه، store-and-forward و recovery را مستقل تست کنید.** GE Historian این دو قابلیت را اعلام می‌کند؛ در پروژه هدف باید با قطع link، restart، clock skew و backlog replay آزمون شوند. [3]
7. **ظرفیت را با workload خودتان validate کنید.** عددهای GPG، مانند بیش از 200000 point و 50 HMI client، evidence آزمون همان پلتفرم‌اند و به 300000 tag/50 کاربر در سامانه هدف تعمیم داده نمی‌شوند. [7]
8. **از تقلید معماری‌های monolithic vendor-specific پرهیز کنید.** دسترسی مستقیم به schema داخلی، coupling UI به driver، و وابستگی historian به availability HMI، قابلیت portability و recovery را کاهش می‌دهد.

## Risks/Unknowns

- Schneider عدد رسمی عمومی برای 300000 tag، 500 سایت، 500 device یا 50 concurrent user در منابع بررسی‌شده ارائه نکرده است.
- GE Vernova عددهای GPG را برای کل iPower/Proficy SCADA تضمین نکرده است؛ deployment و version دقیق باید از datasheet و sizing فروشنده گرفته شود.
- topology و semantics دقیق Geo SCADA redundancy، RPO/RTO، split-brain handling و driver takeover عمومی و کامل در منابع یافت‌شده نبود.
- وجود پروتکل به‌تنهایی conformance کامل را اثبات نمی‌کند. برای IEC 101/104 و DNP3 باید balanced/unbalanced mode، unsolicited data، secure authentication، select/execute و time-tag behavior تست شود.
- درباره retention، compression، backfill ordering و store-and-forward همه driverهای Geo SCADA جزئیات عمومی کافی در دسترس نبود.
- مدل canonical asset/tag و inheritance در هر دو portfolio در صفحات عمومی کامل تعریف نشده است.
- audit trail دقیق برای تغییرات configuration، login، command و acknowledgement در Geo SCADA و مرز آن با event journal باید در نسخه/licence مورد نظر بررسی شود.
- ظرفیت Historian به نرخ تغییر، deadband، event rate، compression، retention و query workload وابسته است؛ «massive volumes» یا «high-speed» در صفحه محصول sizing عددی محسوب نمی‌شوند. [3]
- امنیت production نیازمند بررسی matrix نسخه، patch policy، certificate management، network segmentation، backup/restore و penetration/FAT است؛ brochure claims به‌تنهایی جایگزین آزمون نیستند.
- تاریخ انتشار صفحات و release notes ناهمگون است. پیش از انتخاب نسخه، compatibility matrix و مستندات همان release باید freeze شود.

## Sources

[1]: https://www.se.com/us/en/product-range/61264-ecostruxure-geo-scada-expert/ "EcoStruxure Geo SCADA Expert product page"
[2]: https://www.gevernova.com/software/products/hmi-scada/electric-utility-scada "Proficy Electric Utility SCADA"
[3]: https://www.gevernova.com/software/products/proficy/historian "Proficy Historian"
[4]: https://community.se.com/t5/Geo-SCADA-Knowledge-Base/Supported-Interface-and-Protocol-Versions/ba-p/278019 "Geo SCADA Expert supported interface and protocol versions"
[5]: https://product-help.schneider-electric.com/RemoteOperations/Geo%20SCADA%20Expert%202025/Content/SystemInstallationGuide/SystemPerformanceGuidelines.htm "Geo SCADA Expert system performance guidelines"
[6]: https://community.se.com/t5/Geo-SCADA-Knowledge-Base/Geo-SCADA-Expert-Releases/ba-p/279082 "Geo SCADA Expert releases"
[7]: https://www.gevernova.com/grid-solutions/sites/default/files/2025-09/AAA-platform-Brochure-EN-N50064-Hybrid-202504-R002.pdf "GE Vernova Advanced Automation Applications platform brochure"
[8]: https://www.gevernova.com/software/product-documentation "GE Vernova product documentation and user guides"
[9]: https://www.gevernova.com/software/documentation/mqtt/index.html "GE Vernova MQTT Client documentation"
[10]: https://www.gevernova.com/software/documentation/uaa/index.html "GE Vernova Proficy Authentication documentation"
