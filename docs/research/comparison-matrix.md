# ماتریس مقایسه مستند معماری SCADA برق

## 1. Scope and classification

این سند فقط یافته‌هایی را جمع‌بندی می‌کند که در فایل‌های تحقیق vendorها با ارجاع منبع پشتیبانی شده‌اند. هدف، مقایسه شواهد معماری برای سامانه‌ای با **۵۰۰ سایت، ۵۰۰ device، حداکثر ۳۰۰٬۰۰۰ tag و ۵۰ کاربر همزمان** است؛ فاز اول فقط دریافت و ذخیره داده از RTU simulator است و استقرار cloud در محدوده نیست. پشتیبانی آتی از IEC 60870-5-101، IEC 60870-5-104، DNP3 و پروتکل‌های مشابه یک نیاز ارزیابی است، نه فرض تأییدشده برای همه محصولات.

وضعیت شواهد در این سند:

- **Verified:** قابلیت یا معماری در فایل تحقیق و منبع ارجاعی آن صراحتاً آمده است.
- **Partial:** بخشی از ادعا مستند است، اما نسخه، profile، نقش client/server، شرایط اجرا یا جزئیات عملیاتی کامل نیست.
- **Unknown:** در فایل تحقیق/منابع بررسی‌شده تأیید نشده است؛ نبود شواهد به‌معنای نبود قابلیت نیست.

طبقه‌بندی محصولی باید حفظ شود:

- **SCADA عمومی/صنعتی:** WinCC OA، Ignition، AVEVA System Platform/InTouch، EcoStruxure Geo SCADA Expert، Symphony Plus SCADA و بخشی از Proficy/iPower.
- **Utility control / substation automation:** ABB MicroSCADA X، COM600F و GE GPG/AAA؛ این‌ها به پست، gateway، IED و کنترل utility نزدیک‌ترند.
- **SCADA/EMS/DMS/ADMS تخصصی شبکه:** ABB Network Manager و OSI ADMS؛ وجود قابلیت‌های power-system/operations در آن‌ها به‌معنای جایگزینی خودکار با SCADA پایه نیست.
- **Historian مستقل یا متمایز از acquisition/control:** AVEVA Historian، OSI CHRONUS، MicroSCADA X Historian و GE Proficy Historian.
- **DCS یا safety controller:** در منابع این بررسی، هیچ‌یک از محصولات SCADA عمومی به‌عنوان جایگزین مستند DCS، safety controller یا EMS کامل اثبات نشده‌اند. قابلیت‌های deterministic protection، interlocking ایمنی و state estimation/load-flow/AGC باید جداگانه احراز شوند.

اعداد تبلیغاتی مانند «unlimited»، «millions of tags»، «hundreds of thousands» یا «scalable» benchmark قابل انتقال به هدف پروژه نیستند. تنها اعداد مستند باید در همان scope و configuration منبع خودشان تفسیر شوند.

## 2. Comparison table

| محصول | حوزه | معماری | مقیاس‌پذیری | HA/failover | پروتکل‌ها | historian/buffering | alarm/event | security/RBAC | extensibility | lessons |
|---|---|---|---|---|---|---|---|---|---|---|
| **Siemens WinCC OA** | **Verified:** SCADA بزرگ و پیچیده با archive، alarm/event، visualization و integration؛ DCS/EMS تخصصی در منابع تأیید نشده. [W1-1..3] | **Verified:** client-server و managerهای جدا؛ Event Manager و Data Manager؛ multi-server، توزیع بار، محیط ناهمگون، virtualization و Docker. [W1-2,8] | **Verified:** V3.18 بیش از ۱۰ میلیون tag و ۲٬۰۴۸ server را به‌عنوان سقف معماری اعلام می‌کند. **Partial:** این اعداد به ۵۰۰ سایت/۵۰۰ device/۵۰ کاربر و workload واقعی نگاشت نشده‌اند؛ benchmark لازم است. [W1-2] | **Verified:** Hot Standby، automatic client switch، recovery، همگام‌سازی process image/history، LAN افزونه و DRS دو جفتی. **Partial:** زمان failover و RPO/RTO پروژه‌محور باید اندازه‌گیری شود؛ NGA/Patroni حدود ۱۵–۲۰ ثانیه تشخیص پیش‌فرض دارد. [W1-2,4,9] | **Verified:** IEC 101 serial و IEC 104 TCP؛ IEC 101 فقط Master؛ DNP3، IEC 61850، OPC UA، MQTT، Modbus و Ethernet/IP در فهرست محصول. **Partial:** interoperability و semantics هر profile باید تست شود. [W1-2,5,11,12] | **Verified:** cyclic/event-driven، peripheral timestamp، RAIMA/HDB، RDB، ValueArchive و NGA؛ buffer در recovery و WAL برای database HA. **Partial:** writes/s، retention و حجم عملیاتی ۳۰۰k tag نامعلوم. [W1-2..4,9,13] | **Verified:** alarm class، ۲۵۵ اولویت، alarm/event archive و audit trail. **Partial:** alarm burst، SOE و policyهای برق پروژه تأیید نشده‌اند. [W1-2,13,16] | **Verified:** user/group/permission، authorization levels، read/write authorization، TLS/SSL، certificate encryption و IEC 62443-4-2 در مشخصات. **Partial:** AD/LDAP/OIDC، MFA و domain RBAC کامل نامعلوم. [W1-2,14,15,18] | **Verified:** C++ API و custom manager؛ NGA backend interface و driver API. **Partial:** وابستگی به version/recompile و lifecycle باید مدیریت شود. [W1-2,8,13] | جداسازی managerها و fault domain؛ حفظ original value، source time و quality؛ یک نقطه مسئول ارسال command؛ عدد tag را بدون benchmark به ظرفیت پروژه تبدیل نکنید. Simulator داخلی برای مسیر end-to-end مفید است، اما جای RTU protocol test را نمی‌گیرد. |
| **AVEVA System Platform / InTouch** | **Verified:** SCADA/MES/IIoT object platform؛ InTouch لایه HMI؛ Historian جزء مستقل time-series و alarm/event؛ EMS تخصصی اثبات نشده. [A1-3] | **Verified:** single-box تا client/server و multi-tier؛ application serverهای redundant، application engine، workstation و Historian؛ horizontal scaling با engine. **Partial:** cloud/hybrid فقط گزینه است و با دامنه بدون cloud پروژه یکی نیست. [A3-4] | **Partial:** «unlimited IO/clients» اعلام شده، اما benchmark برای ۳۰۰k tag و ۵۰ session وجود ندارد. [A3] | **Verified:** native redundancy و active/standby application engine. **Unknown/Partial:** RTO/RPO، split-brain، quorum و Historian synchronization عمومی نشده. [A3,5] | **Verified:** OPC UA، MQTT، DNP3، Modbus و IEC 60870؛ Telemetry Server برای DNP3/IEC-60870/Modbus. **Partial:** 101 و 104 جداگانه، transport و command semantics تأیید نشده. [A3,6,7] | **Verified:** Historian برای time-series/alarm/event، block technology، late data و clock mismatch؛ local `.lgh`، Historian یا هر دو و store-and-forward؛ buffered data در Application Server. **Partial:** buffer size، retention و overflow نامعلوم. [A3,9,12,13] | **Verified:** state-based alarming، suppression، shelving، grouping، aggregation؛ alarm/event history و audit trail. **Partial:** audit retention، tamper evidence و پوشش command کامل نامعلوم. [A3,9,14,15] | **Verified:** Windows Authentication، groups/roles، AVEVA Connect، TLS و SSO؛ object security. **Partial:** MFA/PAM، per-site/per-command matrix و ۵۰ session تأیید نشده. [A3,9,16,17] | **Verified:** .NET، DLL، OPC UA/DA، SQL، SOAP، HTTP/S، Python و C# در OMI؛ templates و simulator/preview. **Partial:** SDK عمومی versioned و bulk provisioning نامعلوم. [A1,3,9] | تفکیک Telemetry/communication، application engine، Historian و HMI؛ timestamp منبع را از receive timestamp جدا کنید؛ «unlimited» sizing نیست؛ simulator preview الزاماً IEC/DNP3 outstation نیست. |
| **Ignition** | **Verified:** SCADA ماژولار با Vision، OPC UA، Tag Historian، Alarm Notification، Reporting و SQL Bridge؛ DCS/EMS مستقل اثبات نشده. [I1,2] | **Verified:** Gateway مرکزی؛ scale-out با back-end برای device/tag/history و front-end برای client؛ Gateway Network، Remote Tag Provider، load balancer و EAM. [I3-6] | **Partial:** claims «unlimited/infinite» و میلیون‌ها tag/هزاران تغییر در ثانیه benchmark انتقال‌پذیر نیست؛ عدد مستقیم برای target وجود ندارد. [I1,7] | **Verified:** redundancy دو Gateway، takeover، client redirection و ادامه history؛ back-end، Hub/Spoke و load-balancer patterns. **Partial:** duplicate write، split-brain، protocol reconnect و RPO/RTO نامعلوم. [I8] | **Verified:** OPC UA client/server، DNP3 با event polling/unsolicited/explicit read، IEC 61850 MMS، MQTT/Sparkplug. **Verified/Partial:** native IEC 101/104 در فهرست نیست و نبود native IEC 60870 در پاسخ رسمی آمده؛ converter/third-party لازم است. [I9-12] | **Verified:** sample modes، value/quality/timestamp millisecond؛ Store and Forward با memory/disk/quarantine برای SQL/Internal Historian؛ Core Historian با WAL. [I13] | **Verified:** Alarm Journal، pipelines، remote journal/store-and-forward، audit profile برای tag write/authentication. **Partial:** semantics برق active/clear/ack/shelve/flood باید تست شود؛ two-person approval تأیید نشده. [I14-16] | **Verified:** Classic/SQL/AD و Identity Provider با OIDC/SAML، Security Level، attribute mapping، SSL و zone/service policy. **Partial:** ظرفیت ۵۰ کاربر و matrix per-site/per-command عمومی نیست. [I3,6,18] | **Verified:** modules، Python scripting، historian/tag/alarm/database APIs، OPC UA، Gateway Network و MQTT Engine/Transmission. **Partial:** native-driver SDK و lifecycle آن باید جداگانه بررسی شود. [I6,9,11,17] | ingestion را از presentation جدا کنید؛ Tag/UDT را با asset registry اشتباه نگیرید؛ store-and-forward و quarantine را در outage test کنید؛ scripting/HMI محل protection بحرانی نیست؛ وجود DNP3/OPC UA به‌معنای IEC 101/104 نیست. |
| **ABB Network Manager / MicroSCADA X / COM600F / Symphony Plus** | **Verified:** Network Manager = SCADA/EMS و یکپارچه با DMS/GIS/CIS/OMS؛ MicroSCADA X = SCADA/کنترل پست؛ COM600F = HMI/gateway/automation در پست؛ Symphony Plus = SCADA صنعتی توزیع‌شده؛ Historian مؤلفه جدا. [B1-8] | **Verified:** مرکز کنترل، SYS600 در مرکز/پست، DMS/SDM/Historian و COM600F به‌عنوان edge/site gateway؛ Symphony single-node تا distributed. | **Partial:** COM600F سناریوی ۳۰–۸۰ feeder؛ Historian «صدها هزار مقدار»؛ هیچ benchmark برای target کامل منتشر نشده. [B6,5] | **Verified:** Network Manager full system redundancy؛ MicroSCADA redundant system servers/communication؛ COM600F PRP/HSR و redundant communications. **Partial:** topology، failover time، state sync، RPO/RTO نامعلوم. [B1,6,9] | **Verified:** COM600F IEC 61850، IEC 101/104، DNP3 TCP/serial، Modbus، OPC؛ IEC 101 Master و IEC 104 Master/Slave در اسناد. **Unknown:** OPC UA و MQTT برای محصولات هدف تأیید نشده‌اند. [B6,10,11] | **Verified:** MicroSCADA Historian و local historian در COM600F؛ time master/GPS/SNTP در سناریو. **Unknown:** persistent buffering، replay، duplicate، source timestamp retention و store-and-forward کامل مستند نیست. [B5,6] | **Verified:** Network Manager alarm/event؛ Symphony advanced alarm؛ COM600F alarm/event و disturbance records؛ select-before-execute و interlocking. **Partial:** audit trail مستقل با retention/immutability/export عمومی نیست. [B2,6,7] | **Verified/Partial:** NERC CIP/security posture، IEC 62351-8 در Symphony، access control و reservation در COM600F. **Unknown:** RBAC کامل، AD/LDAP، MFA و two-person approval. [B1,6,7] | **Verified:** COM600F IEC 61131-3؛ Symphony object/property؛ Network Manager operator-training simulator. **Partial:** REST/GraphQL/SDK و connector API عمومی تأیید نشده. [B1,6,7] | کنترل را workflow کنید: select/execute، reservation، interlock و multiple-level control؛ مرکز، edge و historian را جدا کنید؛ canonical model و timestamp/quality را مستقل از پروتکل نگه دارید؛ claims «scalable» sizing نیست. |
| **OSI/Emerson: monarch، OpenEnterprise، Ovation Communication Server، CHRONUS** | **Verified:** monarch = real-time SCADA؛ OSI ADMS/EMS/GMS/DERMS = utility applications؛ CHRONUS = Historian؛ Ovation = DCS/automation؛ OpenEnterprise = SCADA دوردست. این‌ها یک محصول واحد نیستند. [O1-7] | **Verified:** OSI model/common platform؛ OpenEnterprise distributed redundant servers/communication engines؛ Ovation real-time interface، redundancy interface و polling engine. **Partial:** monarch runtime topology عمومی نیست. [O5-7] | **Partial:** OpenEnterprise «هزاران» point و distributed components؛ Ovation حداکثر ۳۲ کانال ارتباطی همزمان/server؛ هیچ‌کدام ظرفیت monarch برای target را ثابت نمی‌کنند. [O5,6] | **Verified:** CHRONUS built-in data redundancy؛ OpenEnterprise distributed redundancy/DR؛ Ovation primary/backup، data shadowing، diagnostic takeover و initialization scan. **Unknown:** monarch replication و RPO/RTO عمومی نیست. [O4-6] | **Verified برای Ovation:** DNP3 C/S، IEC 101/104 controlling/controlled، IEC 103، IEC 61850 MMS، ICCP، Modbus، OPC UA C/S. **Partial برای monarch:** DNP3 Secure Authentication v5 مستند؛ فهرست کامل IEC/OPC/MQTT عمومی نیست. [O5,8] | **Verified:** Ovation periodic/on-demand/spontaneous/by-exception، scan groups، priority و time-tagged processor؛ OpenEnterprise backfill به PI؛ CHRONUS high-performance/redundant. **Partial:** retention/compression/backfill semantics monarch و CHRONUS نامعلوم. [O4-6] | **Verified:** OpenEnterprise alarm categorization/escalation/routing/action engine/audit؛ Ovation RTU alarms و channel-failure alarm؛ monarch جزئیات alarm lifecycle عمومی ندارد. [O5,6] | **Verified:** OpenEnterprise RBAC/user administration/audit؛ OSI ADMS role/authority؛ DNP3 SAv5 برای device/server. **Partial/Unknown:** monarch role matrix، MFA، separation of duties و audit retention نامعلوم. [O2,6,8,9] | **Verified/Partial:** OSI open APIs و monarch C Programming API course؛ OpenEnterprise open database و integration؛ API signatures، compatibility و rate limit عمومی نیست. [O2,6,10] | protocol، state، historian و HMI/API را جدا کنید؛ failover شامل initialization scan و کیفیت دوره قطع باشد؛ DNP3 SAv5 را با RBAC و encryption یکی نگیرید؛ فهرست Ovation را به monarch تعمیم ندهید. |
| **Schneider EcoStruxure Geo SCADA Expert / GE Vernova Proficy-iPower, Historian, GPG/AAA** | **Verified:** Geo SCADA = telemetry/remote SCADA؛ iPower = utility-operation روی iFIX/CIMPLICITY؛ Proficy Historian مستقل؛ GPG/AAA = gateway/HMI/automation. EMS/ADMS جدا از SCADA پایه نگه داشته شود. [S1-3,7] | **Verified:** Geo client/server و server-side drivers؛ storage جدا برای database/history/Event Journal/log؛ iPower standalone یا distributed client-server با remote/web clients؛ GPG distributed. [S2,5,7] | **Verified محدود:** GPG بیش از ۲۰۰٬۰۰۰ point و تا ۵۰ HMI client و بیش از ۱٬۰۰۰ IED در configuration آزموده‌شده خود. **Partial:** به Geo/iPower/کل GE تعمیم‌پذیر نیست و هدف ۳۰۰k tag متفاوت است. [G7] | **Verified:** iPower multiple/redundant servers و automatic failover؛ Proficy Historian collector redundancy/failover/store-and-forward؛ GPG Hot-Hot و Hot-standby «Zero lost» به‌عنوان claim. **Partial:** Geo topology و RPO/RTO عمومی نیست. [S2,3; G7] | **Verified:** Geo DNP3 L4/SAv2، IEC 101/104، MQTT variants، OPC UA C/S؛ iPower DNP3، IEC 101/104، ICCP، IEC 61850، OPC/UA، MQTT؛ GPG IEC 101/104، DNP3 Master/Slave/TCP، OPC UA و ... . **Partial:** conformance، unsolicited، SOE و command semantics باید تست شود. [S4,6; G2,7] | **Verified:** Geo historic/Event Journal و historian interfaces؛ Proficy high-speed collector، store-and-forward، redundancy، compression و REST؛ GPG event/metering/oscillography retrieval. **Partial:** Geo driver buffering، retention و backfill ordering کامل نیست. [S5,3,4] | **Verified:** iPower prioritized alarms، SOE، shelving، electronic signatures، control-fail alarms؛ GPG alarm groups/priority/filter؛ Geo alarm/event و persistence/suppression extensions. **Partial:** Geo audit configuration/login/command کامل عمومی نیست. [G2,7; S1,5,6] | **Verified/Partial:** Geo SSO، 2FA و TLS/DTLS در releaseها؛ iPower authorization/control tagging/e-signature؛ GPG ده گروه و rights قابل تنظیم. **Partial:** matrix دقیق per-site/device/point و version/license باید بررسی شود. [S6; G2; G7] | **Verified/Partial:** Geo .NET/SOAP/SQL/OPC و scripting؛ Proficy Historian REST/open interfaces؛ boundary componentها باید رعایت شود. [S4,6; G3,8] | کانال acquisition را از real-time/HMI/Historian جدا کنید؛ command را stateful کنید با select/execute/interlock/timeout/feedback؛ عدد GPG فقط evidence همان configuration است؛ به database داخلی یا coupling UI-driver وابسته نشوید. |

**ارجاع‌های جدولی:** `W1` = فایل `siemens-wincc-oa.md`، `A` = `aveva-system-platform.md`، `I` = `ignition.md`، `B` = `abb.md`، `O` = `osi-emerson.md`، `S/G` = `schneider-ge.md`. شماره‌ها همان شماره منابع داخل فایل‌های تحقیق هستند.

## 3. Common architectural patterns

### 3.1 تفکیک لایه‌های ingestion، real-time state، historian و presentation

در WinCC OA با managerهای جدا، در Ignition با back-end/front-end Gateway، در AVEVA با Telemetry/Application Engine/Historian/InTouch، در ABB با edge/site gateway و control center، در OSI/Ovation با polling/communication/state/history و در Geo/iPower با server/client/Historian این جداسازی پشتیبانی شده است. پیامد مستند برای پروژه این است که یک فرایند یا یک Gateway نباید هم‌زمان مسئول همه protocol sessionها، queryهای سنگین تاریخی و ۵۰ session کاربری باشد.

### 3.2 مدل canonical مستقل از پروتکل

شواهد object/template/datapoint/UDT/asset model در WinCC OA، AVEVA، Ignition، OpenEnterprise، Symphony Plus، iPower و OSI ADMS دیده می‌شود. الگوی مشترک، جداسازی identity منطقی `site/device/asset/point` از آدرس خام IEC/DNP3/OPC/MQTT است. هر sample باید حداقل value، quality، source timestamp، receive timestamp و communication state را قابل ردیابی نگه دارد؛ این جمع‌بندی معماری است و ادعای schema آماده یک محصول نیست.

### 3.3 افزونگی per fault-domain

در منابع، افزونگی server، communication path، database/historian، edge gateway و network هم‌سطح نیستند. WinCC OA Hot Standby/DRS، Ignition Gateway redundancy، AVEVA application-engine redundancy، ABB full/system/communication redundancy، Ovation primary/backup، iPower redundant servers و Proficy collector redundancy نمونه‌های جداگانه‌اند. بنابراین «وجود HA» به‌تنهایی حفظ sample، alarm، command state و historical consistency را ثابت نمی‌کند.

### 3.4 buffering، replay و timestamp به‌عنوان قرارداد داده

AVEVA store-and-forward و late data، Ignition memory/disk/quarantine و WAL، WinCC OA recovery buffer/WAL، Ovation time-tagged processing، OpenEnterprise backfill و Proficy store-and-forward نشان می‌دهند قطع ارتباط باید از ابتدا مدل شود. تست RTU simulator باید شامل قطع/وصل، backlog، duplicate، out-of-order، clock skew، source/receive timestamp و quality بد باشد.

### 3.5 command به‌عنوان workflow، نه update ساده tag

ABB COM600F select-before-execute/reservation/interlocking، GE iPower select-before-operate/interlock/timeout/e-signature، WinCC OA هشدار duplicate command و OSI/Ovation command/retry/recovery الگوی مشترک ارائه می‌کنند. برای فاز اول read-only، این قابلیت‌ها هنوز پیاده‌سازی نهایی نیستند؛ اما simulator و قرارداد ingestion باید طوری باشند که بعداً command response، correlation و audit قابل اضافه‌شدن باشد.

### 3.6 security چندلایه

RBAC کاربر، authentication سازمانی، protocol authentication مانند DNP3 SAv5، TLS/DTLS، segmentation، audit و authorization command قابلیت‌های متفاوت‌اند. هیچ سند بررسی‌شده آن‌ها را یک feature واحد و کامل نشان نمی‌دهد. برای سامانه بدون cloud، zone boundary، identity، certificate/key lifecycle، least privilege و audit باید جداگانه ارزیابی شوند.

### 3.7 ظرفیت‌سنجی بر پایه workload

هیچ فایل تحقیقی benchmark عمومی و قابل انتقالی برای ترکیب ۵۰۰ سایت، ۵۰۰ device، ۳۰۰٬۰۰۰ tag و ۵۰ کاربر ارائه نمی‌کند. پارامترهای لازم برای load test عبارت‌اند از نرخ تغییر، scan/subscription، نرخ historian write، alarm burst، historical query concurrency، protocol connections، retention، اندازه backlog و رفتار failover؛ تعداد tag به‌تنهایی معیار کافی نیست.

## 4. Patterns not to copy blindly

1. **ادعاهای unlimited/scalable را ظرفیت قراردادی ندانید.** این موضوع در AVEVA، Ignition، ABB، OSI و Schneider/GE صراحتاً نیازمند benchmark دانسته شده است.
2. **عدد یک component را به کل portfolio تعمیم ندهید.** نمونه‌ها: ۱۰ میلیون tag در WinCC OA V3.18، ۳۰–۸۰ feeder در COM600F، ۳۲ کانال Ovation، و بیش از ۲۰۰٬۰۰۰ point/۵۰ HMI در GPG فقط به scope همان منبع مربوط‌اند.
3. **وجود نام IEC 60870 را معادل تأیید جداگانه 101 و 104 ندانید.** نقش Master/Slave، balanced/unbalanced، transport، time-tagging و command profile باید با simulator و RTU واقعی تست شود.
4. **فهرست پروتکل یک محصول را به محصول دیگری از همان vendor منتقل نکنید.** فهرست Ovation را به monarch، و فهرست COM600F را به Network Manager/SYS600 بدون سند اختصاصی تعمیم ندهید.
5. **HA سرور را با data-loss-free historian یا command safety یکی نگیرید.** split-brain، state replication، backlog، duplicate command، RPO/RTO و recovery هر fault-domain باید مستقل آزموده شوند.
6. **event/alarm را audit trail حقوقی فرض نکنید.** alarm journal برای عملیات است؛ audit باید actor، role، target، old/new، reason، زمان‌ها و نتیجه تغییر را با retention و tamper policy داشته باشد.
7. **HMI scripting، Tag write یا API عمومی را محل protection/interlocking بحرانی قرار ندهید.** منابع، SCADA را supervisory معرفی می‌کنند؛ safety/deterministic protection در RTU/PLC/relay باقی می‌ماند.
8. **Tag hierarchy را asset registry یا topology برق ندانید.** UDT/template/datapoint برای acquisition و reuse مفید است، اما site/device/feeder/bay و provenance باید metadata پایدار جدا داشته باشند.
9. **historian را بدون policy ظرفیت، back-pressure، retention و recovery اضافه نکنید.** وجود archive به‌تنهایی exactly-once، unlimited retention یا backfill کامل را ثابت نمی‌کند.
10. **MQTT را جایگزین semantics پروتکل utility نکنید.** QoS، retained message، ordering، deduplication، reconnect، command و quality باید صریحاً قرارداد شوند.

## 5. Implications for our project

این بخش طراحی نهایی نیست؛ فقط پیامدهای شواهد برای تصمیم‌گیری معماری و آزمون را بیان می‌کند.

### 5.1 انتخاب الگوی استقرار برای فاز اول

برای RTU simulator، شواهد vendorها از مرزبندی زیر حمایت می‌کنند: **simulator/driver adapter → canonical ingestion و quality → real-time state → historian write path → alarm/event → HMI/API**. در فاز اول می‌توان read-only باقی ماند، ولی contract داده باید source timestamp، receive timestamp، quality، sequence، communication state و reason-for-change را حفظ کند. این کار اتصال آتی IEC 101/104 و DNP3 را به مدل داخلی وابسته نمی‌کند.

### 5.2 الزام‌های پروتکل

WinCC OA، ABB، AVEVA، OSI/Ovation و Schneider/GE شواهدی برای IEC/DNP3 دارند، اما سطح تأیید متفاوت است. Ignition در منابع بررسی‌شده native IEC 101/104 ندارد و به converter/third-party نیاز دارد. در انتخاب هر platform باید برای هر نسخه و license، matrix جداگانه‌ای برای `101/104، DNP3، client/server یا master/slave، spontaneous/unsolicited، timestamp، quality، command و reconnect` تهیه و با simulator و RTU واقعی FAT شود.

### 5.3 هدف ۳۰۰٬۰۰۰ tag و ۵۰ کاربر

هیچ ادعای مستندی در فایل‌ها این ترکیب را guarantee نمی‌کند. پذیرش باید با بار واقعی یا نزدیک به واقعی انجام شود: نرخ تغییر چند سطح، burst آلارم، ۵۰ session، historical query هم‌زمان، قطع WAN/RTU، backlog replay، restart، failover و retention. نتیجه باید CPU/RAM/disk/network، ingest latency، historian write latency، query latency، recovery time و data-loss/duplication را گزارش کند.

### 5.4 طراحی ظرفیت و failure domain

شواهد به partition کردن سایت‌ها و اتصال‌ها اشاره دارند. پیامد پروژه‌ای آن، بررسی worker/connection group مستقل برای سایت‌ها یا نواحی، bounded queue، reconnect backoff و عدم وابستگی query تاریخی به polling است. اینکه این partition به‌صورت process، service، node یا product component پیاده شود در این ماتریس تعیین نشده است.

### 5.5 تاریخچه و کیفیت

برای هر point، حداقل این معنای داده باید قابل query باشد: مقدار خام، مقدار نرمال‌شده/نمایشی، quality، source timestamp، receive/persist timestamp، sequence، protocol address، source identity و communication state. این تفکیک مستقیماً از شواهد WinCC OA، AVEVA، Ignition، Ovation، COM600F و GE Historian پشتیبانی می‌شود؛ اما schema و retention نهایی خارج از scope این سند است.

### 5.6 امنیت و کنترل

با توجه به بدون-cloud بودن فاز اول، ارزیابی باید بر local/on-prem deployment، network zones، operator/engineer/admin separation، certificate/TLS، protocol authentication، audit و backup/restore متمرکز باشد. ۵۰ کاربر همزمان را نباید با ۵۰ مجوز یا ۵۰ account اشتباه گرفت؛ session، query و alarm concurrency باید جداگانه اندازه‌گیری شود.

### 5.7 مرز SCADA با EMS/DMS/DCS

ABB Network Manager و OSI ADMS قابلیت‌های تخصصی utility control را نشان می‌دهند، اما این شواهد نباید به SCADA عمومی مانند Ignition، WinCC OA یا Geo SCADA تعمیم داده شود. برعکس، وجود Historian یا SCADA در یک portfolio، وجود EMS state estimation، load-flow، AGC، market یا DCS deterministic را ثابت نمی‌کند. اگر این قابلیت‌ها در آینده لازم شوند، باید به‌عنوان workstream و evidence matrix مستقل ارزیابی شوند.

## 6. Evidence gaps

1. benchmark مستقل برای ۳۰۰٬۰۰۰ tag، ۵۰۰ سایت، ۵۰۰ device و ۵۰ کاربر همزمان در همه محصولات.
2. نرخ تغییر مجاز، protocol connection limits، alarm burst، historian writes/s و historical query concurrency.
3. RTO/RPO عملی، split-brain/quorum، state replication و رفتار rolling upgrade در هر محصول.
4. buffer size، overflow policy، replay ordering، deduplication، backfill و retention واقعی برای هر driver.
5. source timestamp، clock synchronization، SOE و out-of-order semantics برای IEC 101/104 و DNP3 در نسخه هدف.
6. conformance جزئیات IEC 101/104: balanced/unbalanced، Master/Slave، spontaneous، time-tagged types و command profile.
7. DNP3 details شامل unsolicited، secure authentication، object/group/class coverage و reconnect behavior.
8. quality code mapping، substituted/stale/bad/out-of-range و propagation آن تا Historian/HMI.
9. schema canonical asset/device/tag و امکان bulk provisioning/versioned migration برای ۵۰۰ سایت.
10. API/SDK versioning، rate limits، authentication، deployment lifecycle و connector maintenance.
11. RBAC دامنه‌ای per-site/per-device/per-point/per-command، MFA/PAM، federation، session control و separation of duties.
12. audit trail مستقل از alarm/event با immutability، export، retention و پوشش login/configuration/acknowledge/command.
13. license/option و compatibility matrix نسخه هدف؛ مخصوصاً در portfolioهایی که چند component یا نام تجاری دارند.
14. برای deployment بدون cloud: offline behavior، patch/upgrade، backup/restore، certificate lifecycle و disaster recovery در topology واقعی.

## 7. Sources

### فایل‌های تحقیق مبنا

- [W1] `/home/ubuntu/mysacada/docs/research/vendors/siemens-wincc-oa.md` — منابع [1] تا [18] همان فایل.
- [A] `/home/ubuntu/mysacada/docs/research/vendors/aveva-system-platform.md` — منابع [1] تا [17] همان فایل.
- [I] `/home/ubuntu/mysacada/docs/research/vendors/ignition.md` — منابع [1] تا [18] همان فایل.
- [B] `/home/ubuntu/mysacada/docs/research/vendors/abb.md` — منابع [1] تا [11] همان فایل.
- [O] `/home/ubuntu/mysacada/docs/research/vendors/osi-emerson.md` — منابع [1] تا [10] همان فایل.
- [S/G] `/home/ubuntu/mysacada/docs/research/vendors/schneider-ge.md` — منابع [1] تا [10] همان فایل.

برای جلوگیری از تکرار URLهای طولانی، ارجاع‌های داخل جدول مانند `[W1-5]` یا `[G7]` به منابع شماره‌گذاری‌شده در فایل تحقیق متناظر اشاره می‌کنند. منابع بیرونی جدیدی خارج از این شش فایل به این ماتریس اضافه نشده است.
