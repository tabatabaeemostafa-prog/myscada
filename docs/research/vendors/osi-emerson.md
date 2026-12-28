# OSI / Emerson utility control و SCADA

## Scope

این گزارش محصولات و اسناد رسمی Emerson و AspenTech OSI را در حوزه شبکه برق، آب، انرژی و SCADA پوشش می‌دهد. تمرکز اصلی بر **AspenTech OSI monarch™** و محصولات مرتبط OSI است. برای جزئیات فنی جمع‌آوری داده، پروتکل و افزونگی، اسناد رسمی Emerson درباره **Ovation SCADA Communication Server** و **OpenEnterprise SCADA** نیز بررسی شده‌اند؛ این دو محصول از نظر دامنه محصولی با monarch یکسان نیستند و در متن جدا نگه داشته شده‌اند.

جایگاه محصولی بر اساس اسناد رسمی چنین است:

- **monarch:** پلتفرم SCADA بلادرنگ برای پایش و کنترل و آگاهی موقعیتی. صفحه محصول آن را DCS یا Historian معرفی نمی‌کند. [1]
- **OSI EMS، ADMS، GMS و DERMS:** مجموعه‌های کاربردی تخصصی شبکه و بازار برق که بر یک پلتفرم real-time/SCADA مشترک بنا می‌شوند. OSI ADMS به‌صراحت از SCADA، OMS، DERMS، مدل شبکه و کاربردهای تحلیلی در یک راهکار یکپارچه نام می‌برد. [2] [3]
- **OSI CHRONUS Historian:** محصول مستقل Historian برای مخزن داده، ذخیره‌سازی امن، مقیاس‌پذیری داده و نمایش/تحلیل context-rich. [4]
- **Ovation:** پلتفرم اتوماسیون و DCS برق/آب Emerson. Ovation SCADA Communication Server یک gateway/communication server برای اتصال RTUها به پایگاه داده و شبکه Ovation است، نه خود monarch. [5]
- **OpenEnterprise:** SCADA قدیمی‌تر Emerson برای عملیات نفت و گاز و دارایی‌های دوردست. سند رسمی آن معماری توزیع‌شده، سرورهای ارتباطی، polling engine، مدل دارایی، alarm و audit را تشریح می‌کند. [6]

این گزارش ظرفیت هدف پروژه را تأیید محصولی نمی‌کند. عددهای ۵۰۰ سایت، ۵۰۰ دستگاه، ۳۰۰٬۰۰۰ تگ و ۵۰ کاربر همزمان فقط به‌عنوان معیار معماری پروژه استفاده می‌شوند، زیرا برای monarch در منابع عمومی بررسی‌شده ظرفیت عددی معتبر منتشر نشده است.

## Verified Findings

### 1. معماری استقرار و مقیاس‌پذیری

AspenTech monarch به‌صورت عمومی به‌عنوان پلتفرمی feature-rich و flexible برای پایش و کنترل real-time معرفی شده و نسخه managed cloud-hosted نیز در صفحه محصول ذکر شده است. [1] این صفحه معماری اجزای runtime، مرزهای deployment، تعداد nodeها یا سقف tag را منتشر نمی‌کند.

OSI ADMS روی پلتفرم SCADA بلادرنگ و با معماری، فناوری و رابط کاربری مشترک ساخته شده است. مدل شبکه، داده real-time و connectivity data در یک مدل عملیاتی استفاده می‌شوند و کاربردهای SCADA، DMS و OMS به‌صورت ماژولار در مجموعه قرار می‌گیرند. [2] سند رسمی acquisition نیز OSI را شامل monarch به‌عنوان real-time platform و محصولات Cumulus و Chronus معرفی می‌کند و در کنار SCADA، field communications، alarming، trending، visualization، load shed، study mode و APIها قرار می‌دهد. [7]

در OpenEnterprise، سند رسمی صریحاً از رشد از یک سایت تا سامانه‌های پیچیده با هزاران چاه یا metering point، تعداد نامحدود توصیف‌شده برای distributed server، polling engine و remote workstation/terminal client، و پشتیبانی از سرور و communication engine توزیع‌شده و redundant صحبت می‌کند. این ادعا به OpenEnterprise مربوط است، نه ظرفیت تأییدشده monarch. [6]

در Ovation SCADA Communication Server، معماری شامل سه بخش اصلی است: real-time data interface، redundancy interface و polling engine. سرور می‌تواند به شبکه موجود Ovation متصل شود و داده‌ها در Ovation database برای operator، engineer، historian و report server قرار می‌گیرند. [5]

**الگوی قابل استفاده برای پروژه:** مرزهای زیر را جدا نگه دارید: لایه protocol/collector، لایه مدل و کیفیت داده، لایه real-time state، لایه historian، لایه alarm/event، و لایه HMI/API. مستندات OSI نشان می‌دهند که یک مدل مشترک و رابط کاربری مشترک برای کاربردهای عملیاتی ارزش دارد، اما برای پروژه ۳۰۰٬۰۰۰ تگ باید ظرفیت هر لایه جداگانه آزموده شود.

### 2. High Availability، redundancy، failover و recovery

صفحه رسمی CHRONUS می‌گوید مخزن داده آن با built-in data redundancy مقیاس می‌گیرد و ذخیره‌سازی و پروتکل‌های ارتباطی به‌صورت native رمزنگاری می‌شوند. [4] صفحه عمومی monarch فقط از posture امنیتی و cloud scalability سخن می‌گوید و جزئیات hot-standby، quorum، RPO/RTO، replication یا failover را ارائه نمی‌کند. [1]

OpenEnterprise از distributed redundant server و communication engine، معماری‌های امن با offsite disaster recovery و چند سطح redundancy برای کاربردهای mission-critical نام می‌برد. [6] سند Ovation سازوکار دقیق‌تری توصیف می‌کند: سرور primary و backup، data shadowing، پایش تشخیصی، واگذاری مسئولیت ارتباطی به backup در خرابی primary و initialization/confidence scan پس از بازگشت لینک. [5]

برای لینک‌های میدانی، Ovation تعداد retry، timeout، retransmit، incomplete data، busy signal، جایگزینی مسیر ارتباطی و بازگردانی خودکار کانال را مدیریت می‌کند. خرابی کانال به‌عنوان alarm در پایگاه داده ثبت می‌شود و نقاط وابسته تا بازگشت لینک timed out گزارش می‌شوند. [5]

**قابل اقتباس:** failover باید برای collector، مسیر ارتباطی، سرویس state و historian مستقل تعریف شود. recovery باید شامل تشخیص خرابی، جلوگیری از دو primary، بازنشانی وضعیت ارتباط، initialization scan و مشخص‌کردن کیفیت داده‌های دوره قطع باشد. برای monarch، نوع replication و اعداد RPO/RTO در اسناد عمومی نامشخص است و نباید بدون سند در طراحی فرض شود.

### 3. پروتکل‌ها و اتصال به RTU

سند رسمی Ovation SCADA Communication Server فهرست زیر را منتشر می‌کند: DNP3 Client/Server، IEC 60870-5-101 در نقش controlling و controlled، IEC 60870-5-103، IEC 60870-5-104 در نقش controlling و controlled، IEC 61850 MMS، ICCP، Modbus، و OPC UA Client/Server. [5] این فهرست برای Ovation communication server است.

سند امنیتی Emerson تأیید می‌کند که DNP3 Secure Authentication v5 در OpenEnterprise و monarch پشتیبانی شده است و برای تجهیزات/سرورهای انتخاب‌شده authentication کنترل‌ها و configuration actions را فراهم می‌کند. [8] همان سند می‌گوید تغییرات پروتکل امن ROC/ROC+ نیز در OpenEnterprise و monarch پیاده‌سازی شده‌اند. [8]

برای OpenEnterprise، سند رسمی پشتیبانی از Modbus و DNP3 را صریحاً ذکر می‌کند و آن را برای اتصال RTUها و EFMها به enterprise به‌کار می‌برد. [6]

برای **monarch به‌طور خاص**، منابع عمومی رسمی بررسی‌شده فهرست کامل driverها و نقش client/server برای IEC 60870-5-101، IEC 60870-5-104، DNP3، OPC UA و MQTT را منتشر نمی‌کنند. DNP3/SAv5 مستند است؛ وجود MQTT و جزئیات OPC UA یا IEC 60870 در monarch از این منابع قابل تأیید نیست. بنابراین در فاز اول، adapterهای RTU simulator باید بر اساس driver و license واقعی محصول انتخاب و با تست interoperability تأیید شوند.

**درس طراحی:** پروتکل را از مدل داخلی جدا کنید و برای هر نقطه این موارد را نگه دارید: source protocol، station/device address، object/index، engineering unit، raw value، timestamp source، receive timestamp، quality، command permission و last-successful communication time. برای DNP3، secure authentication باید جدا از encryption شبکه و identity کاربر طراحی شود.

### 4. مدل داده، tag/device/asset و کیفیت داده

OpenEnterprise از asset modelهایی نام می‌برد که business object را با alarm، historical data و graphics مرتبط می‌کنند. RTU template و object-oriented development برای راه‌اندازی سریع‌تر دارایی‌های تکرارشونده معرفی شده است. [6] همین سند automated database build از Emerson ROC و ControlWave RTU را نیز ذکر می‌کند. [6]

OSI ADMS یک common network model دارد که داده real-time، مدل الکتریکی و connectivity را ترکیب می‌کند. GIS interface می‌تواند مدل شبکه را به‌صورت incremental و on-demand یا دوره‌ای به‌روزرسانی کند. [2]

سند Ovation می‌گوید value، status و diagnostic information در Ovation database ذخیره می‌شوند و برای اجزای دیگر در دسترس‌اند. همچنین time-tagged data processor برای داده‌های timestampدارِ ارائه‌شده توسط RTU/protocol وجود دارد. [5]

این شواهد از یک مدل چندلایه پشتیبانی می‌کنند: site/device/point در لایه اتصال؛ asset و مدل شبکه در لایه معنایی؛ و tag/value/status در لایه real-time. با این حال، schema عمومی monarch برای tag، asset، quality code، time semantics و versioning منتشر نشده است.

**الگوی قابل استفاده:** کیفیت را یک فیلد مستقل از مقدار بدانید و دست‌کم حالت‌های good، uncertain، bad، timeout، substituted، out-of-range و manually-entered را پوشش دهید. timestamp منبع را از timestamp دریافت و timestamp ثبت historian جدا نگه دارید. تغییر مدل و mapping را version کنید.

### 5. جمع‌آوری، buffering، timestamp و ذخیره‌سازی تاریخی

Ovation polling engine از polling دوره‌ای، on-demand، spontaneous و by-exception، scan group، priority و چند scan rate پشتیبانی می‌کند. demand scan برای واکنش سریع‌تر به متغیرهای مشخص قابل استفاده است و unsolicited message نیز پذیرفته می‌شود. [5]

همان سند می‌گوید process data، status change و diagnostics در database مرکزی قرار می‌گیرند و historian برای online storage، offline archiving، sorting، analysis و reporting داده‌های SCADA استفاده می‌شود. داده timestampدار RTU توسط time-tagged data processor دریافت می‌شود. [5]

OpenEnterprise برای قطع ارتباط با field، historical data را به PI historian backfill می‌کند و در سناریوهای ارتباطی پیچیده، data integrity را هدف قرار می‌دهد. [6] این سازوکار به OpenEnterprise/DeltaV RTU Connect مربوط است و قابلیت عمومی monarch محسوب نمی‌شود.

CHRONUS به‌صورت رسمی به‌عنوان مخزن داده high-performance با data scaling، data redundancy، secure storage و context-rich visualization معرفی شده است، اما public product page جزئیات retention، compression، sampling، WAL، offline buffer، backfill API یا timestamp precedence را بیان نمی‌کند. [4]

**الگوی قابل استفاده:** collector باید buffer محلی محدود با سیاست retention و replay داشته باشد؛ replay باید idempotent و همراه quality و source timestamp باشد. historian باید write path را از query path جدا کند. در تست فاز اول، قطع لینک، restart شبیه‌ساز، clock skew، duplicate، out-of-order و backfill باید سناریوهای اصلی باشند.

### 6. Alarm، event و audit trail

monarch در مواد رسمی OSI در کنار alarming، trending و visualization قرار گرفته است. [7] OSI ADMS نیز switching و tagging و مدل شبکه واحد را برای کاهش ریسک وضعیت ناایمن مطرح می‌کند. [2]

OpenEnterprise به‌طور مشخص alarm categorization و escalation، routing بر اساس area of responsibility، action engine برای واکنش به alarm/event و گزارش‌گیری و trend real-time/historical دارد. [6] همان سند role-based access control، user administration و audit trails را برای ثبت تغییرات و سطح دسترسی بیان می‌کند. [6]

Ovation communication server داده‌ها، پیام‌ها و alarmهای RTU را دریافت و گزارش می‌کند و خرابی لینک را به‌عنوان alarm ثبت می‌کند. [5]

برای monarch، جزئیات عمومی درباره alarm shelving، suppression، flood analytics، event sequence of events، acknowledgment model، operator journal و audit schema منتشر نشده است. این موارد باید در RFI/آزمایش محصول پرسیده شوند.

### 7. کنترل real-time و مدیریت command/write

monarch به‌صورت رسمی برای real-time monitoring and control معرفی شده است. [1] OSI ADMS نیز monitor and control، switching، tagging و کاربردهای control مانند Volt/VAR، FLISR و feeder reconfiguration را در مجموعه خود دارد. [2]

Ovation communication server فرمان‌های کنترلی را به RTU می‌فرستد، process data را بر اساس محاسبه کنترلی یا فرمان operator به RTU منتقل می‌کند، و برای link failure و retry رفتار مشخص دارد. [5]

OpenEnterprise نیز data acquisition and control و bi-directional data sharing and control با DeltaV را پشتیبانی می‌کند. [6]

**درس طراحی:** command را به‌عنوان رویداد stateful بسازید، نه update ساده tag. command باید شامل درخواست‌کننده، نقش، زمان، هدف، مقدار، interlock نتیجه، مرحله select-before-operate در صورت نیاز، ارسال، پاسخ device، timeout، retry policy و نتیجه نهایی باشد. دوفرمان همزمان، stale command و برگشت وضعیت باید صریح مدیریت شوند. وجود این جزئیات برای monarch از منابع عمومی تأیید نمی‌شود.

### 8. امنیت، RBAC و تفکیک سطح دسترسی

OpenEnterprise به role-based access control، user administration و audit trail اشاره می‌کند. [6] OSI ADMS از integrated security architecture و flexible authority and role management برای دسترسی real-time و corporate سخن می‌گوید. [2]

Emerson در راهنمای امنیتی برق و آب از IEC 62443، segmentation، backup/recovery، incident response، MFA، حذف shared account، حداقل‌سازی دسترسی privileged و پایش مجوزها حمایت می‌کند. [9] این راهنما اصول استقرار امن است و جایگزین جزئیات محصولی monarch نیست.

در لایه field، DNP3 SAv5 برای احراز هویت device و server و محدودکردن actionهای control/configuration مستند شده است. [8] این احراز هویت پروتکل باید از RBAC اپراتور و identity سازمانی جدا باشد.

monarch به‌صورت تبلیغاتی «leading cybersecurity posture» و ابزارهای compliance را ذکر می‌کند، اما public page جزئیات model نقش، federation، MFA، separation of duties، audit retention و authorization command را منتشر نمی‌کند. [1]

### 9. API، SDK، extensibility و simulator/integration patterns

مواد رسمی OSI acquisition، APIها را در کنار monarch و پلتفرم real-time ذکر می‌کنند. [7] بروشور OSI ADMS نیز open interfaces و many open APIs و GIS interface API را ذکر می‌کند. [2]

در آموزش رسمی AspenTech، دوره‌ای برای ساخت custom application با monarch C Programming API معرفی شده است؛ صفحه عمومی دوره وجود این دوره و API را نشان می‌دهد، اما signature، compatibility، authentication، rate limit و پشتیبانی نسخه‌ای API را منتشر نمی‌کند. [10]

OpenEnterprise با open database architecture و integration با PI، FlowCal و DeltaV RTU Connect معرفی شده است. [6] Ovation نیز open programming tools و driverهای متعدد دارد. [5]

برای **شبیه‌ساز RTU**، الگوی قابل استفاده این است که simulator از همان contract پروتکل واقعی استفاده کند: unsolicited و poll response، timestamp source، quality، timeout، reconnect، command acknowledgment و خطای پروتکل را تولید کند. یک mock REST یا تزریق مستقیم به database برای تست integration، جایگزین تست driver واقعی نیست. برای monarch API عمومی، simulator رسمی یا SDK قابل دانلود در منابع بررسی‌شده پیدا نشد.

### 10. ظرفیت‌های عددی و تناسب با هدف پروژه

تنها ظرفیت عددی روشن در منابع بررسی‌شده مربوط به Ovation SCADA Communication Server است: حداکثر ۳۲ کانال ارتباطی همزمان در هر server. [5] این عدد ظرفیت کانال ارتباطی Ovation است و نباید به tag، site یا monarch تعمیم داده شود.

OpenEnterprise از «هزاران» well یا metering point و تعداد نامحدود توصیف‌شده برای distributed server، polling engine و client سخن می‌گوید، اما این عبارت حد طراحی یا benchmark مستقل نیست. [6]

برای monarch، CHRONUS و مجموعه OSI هیچ عدد عمومی معتبر برای ۳۰۰٬۰۰۰ tag، ۵۰۰ سایت، ۵۰۰ device یا ۵۰ کاربر همزمان در منابع رسمی بررسی‌شده تأیید نشد. برای پذیرش معماری، آزمون بار باید با نرخ‌های scan متفاوت، درصد تغییرات، burst alarm، historian retention، failover و تعداد session واقعی انجام شود.

## Architecture Lessons

### الگوهای قابل استفاده

1. **تفکیک ingestion از state و historian:** polling و protocol session نباید مستقیماً به queryهای تاریخی وابسته باشد.
2. **مدل canonical با منشأ داده:** هر مقدار باید source identity، point identity، source timestamp، receive timestamp، quality و communication state داشته باشد.
3. **مدل دارایی/قالب:** asset model و template برای سایت‌ها و دستگاه‌های تکرارشونده زمان commissioning و خطای mapping را کم می‌کند. این الگو در OpenEnterprise مستند است. [6]
4. **کانال‌ها و مسیرهای ارتباطی مستقل:** primary/backup، retry، timeout و recovery را به‌صورت observable و قابل audit طراحی کنید. [5]
5. **تاریخچه مقاوم به قطع:** local buffer، replay، backfill و idempotency را از روز اول در قرارداد collector قرار دهید. [5] [6]
6. **کنترل به‌عنوان workflow:** authorization، interlock، select/execute، acknowledgment، timeout و result باید eventهای قابل ردیابی باشند.
7. **امنیت در چند مرز:** هویت کاربر، مجوز command، authentication پروتکل، segmentation شبکه و رمزنگاری storage را یک قابلیت واحد فرض نکنید. [8] [9]
8. **مدل مشترک برای کاربردها:** اگر بعداً EMS/ADMS افزوده می‌شود، model connectivity و asset را از ابتدا versioned و قابل توسعه نگه دارید. [2]

### ویژگی‌هایی که نباید بدون اثبات تقلید شوند

- عبارت‌های بازاریابی مانند «high-performance»، «cloud scalable»، «best-in-class cybersecurity» را به ظرفیت، latency یا SLA تبدیل نکنید. [1] [4]
- عدد «هزاران» در OpenEnterprise را benchmark یا سقف monarch فرض نکنید. [6]
- فهرست پروتکل Ovation SCADA Communication Server را فهرست monarch ندانید. [5]
- وجود DNP3 SAv5 را به معنای رمزنگاری کامل همه مسیرها یا authorization کامل اپراتور تلقی نکنید. [8]
- وجود Historian را به معنای backfill، compression، retention نامحدود یا exactly-once ننویسید مگر در سند نسخه محصول یا آزمون تأیید شود.
- یک database مرکزی یا معماری all-in-one را برای ۳۰۰٬۰۰۰ tag بدون جداسازی write/query، partitioning و load test تقلید نکنید.
- command را با update مستقیم مقدار جایگزین نکنید؛ audit، idempotency، interlock و نتیجه device الزامی است.

## Risks/Unknowns

- نسخه، نام تجاری، مالک محصول و roadmap monarch در گذار Emerson/OSI به AspenTech Digital Grid Management باید در procurement تأیید شود؛ صفحه رسمی می‌گوید OSI اکنون بخشی از Digital Grid Management است. [3]
- ظرفیت رسمی monarch برای tag، site، device، scan rate، alarm rate، historian ingest و concurrent user در منابع عمومی بررسی‌شده منتشر نشده است.
- فهرست کامل driverهای monarch و پشتیبانی دقیق IEC 60870-5-101، IEC 60870-5-104، DNP3، OPC UA و MQTT عمومی نیست؛ DNP3 SAv5 مستند است، اما MQTT و جزئیات باقی پروتکل‌ها باید از vendor دریافت و تست شوند. [8]
- semantics کیفیت داده، timestamp precedence، clock synchronization، sequence-of-events و رفتار out-of-order برای monarch عمومی نشده است.
- جزئیات HA شامل topology، split-brain prevention، replication mode، RPO/RTO، backup consistency، rolling upgrade و disaster recovery به‌صورت عمومی ارائه نشده است.
- API/SDK monarch و C Programming API در منابع آموزشی اشاره شده، اما نسخه‌پذیری، مجوز، امنیت، rate limit و نمونه integration عمومی نیست. [10]
- alarm lifecycle، shelving/suppression، flood handling، operator acknowledgment و audit schema برای monarch نیازمند سند محصول یا demo فنی است.
- cloud-hosted monarch در صفحه محصول ذکر شده، اما region، tenancy، data residency، network path به OT، offline operation و مسئولیت‌های shared security مشخص نشده است. [1]
- برای هدف پروژه، ظرفیت‌سنجی باید با RTU simulator واقعی و پروفایل بار شامل ۳۰۰٬۰۰۰ tag، ۵۰۰ سایت/دستگاه، ۵۰ کاربر، burst و قطع ارتباط انجام شود؛ منابع محصولی عمومی جایگزین این آزمون نیستند.

## Sources

[1]: https://www.aspentech.com/en/products/dgm/aspentech-osi-monarch "AspenTech OSI monarch product page"
[2]: https://www.aspentech.com/-/media/aspentech/home/resources/brochure/pdfs/fy22/q4/at-07837_adms_brochure.pdf "AspenTech OSI Advanced Distribution Management System brochure"
[3]: https://www.aspentech.com/en/acquisition/osi "AspenTech Digital Grid Management / OSI products"
[4]: https://www.aspentech.com/en/products/dgm/aspentech-osi-chronus-historian "AspenTech OSI CHRONUS Historian product page"
[5]: https://www.emerson.com/is/content/emerson/en/corporate/shared-assets/documents/pws_002881-ovation-scada-communication-server.pdf "Ovation SCADA Communication Server data sheet"
[6]: https://www.emerson.com/is/content/emerson/it/final-control/pressure-management/common-applications/overpressure-protection/documents/openenterprise-scada-system-version-3-2-en-132270.pdf "OpenEnterprise v3 SCADA System brochure"
[7]: https://www.emerson.com/documents/corporate/osi-inc-presentation-en-us-7072768.pdf "Emerson presentation: Open Systems International acquisition"
[8]: https://www.emerson.com/documents/automation/cybersecurity-emerson-s-scada-solutions-for-oil-gas-en-10087932.pdf "CyberSecurity and Emerson’s SCADA Solutions for Oil & Gas"
[9]: https://www.emerson.com/is/content/emerson/en/corporate/shared-assets/documents/pws_010684-cybersecurity-guidebook-for-the-power-and-water-industries.pdf "Cybersecurity Guidebook for the Power and Water Industries"
[10]: https://esupport.aspentech.com/universitytraininghome "AspenTech expert-led training and monarch API course catalog"
