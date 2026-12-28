# بررسی ABB utility and automation SCADA offerings

## Scope

این بررسی بر سبد ABB/Hitachi Energy برای اتوماسیون و مدیریت شبکه برق متمرکز است: **ABB Network Manager** در نقش SCADA/EMS/DMS مرکز کنترل، **MicroSCADA X** شامل SYS600، DMS600، SDM600 و Historian برای اتوماسیون پست و کنترل شبکه، و **COM600F** به‌عنوان کنترلر، HMI و gateway سطح پست. **ABB Ability Symphony Plus SCADA** نیز برای نشان‌دادن الگوهای SCADA توزیع‌شده و صنعتی بررسی شده است. این محصولات یک سیستم واحد با یک مدل انتشار یا یک ظرفیت مشترک نیستند؛ نام‌ها، نسل محصول و مالکیت تجاری در طول زمان تغییر کرده است.

هدف، استخراج الگوهای قابل استفاده برای سامانه‌ای با ۵۰۰ سایت، ۵۰۰ دستگاه، حداکثر ۳۰۰٬۰۰۰ تگ و ۵۰ کاربر همزمان است. این سند محصول ABB را توصیف می‌کند و طراحی نهایی پروژه را تعیین نمی‌کند. ظرفیت‌های عددی پروژه هدف با ظرفیت منتشرشده ABB یکی فرض نشده‌اند.

## Verified Findings

### 1. حوزه واقعی محصول و جایگاه

**Network Manager** یک راهکار مرکز کنترل است که در اطلاعیه رسمی ABB با عنوان SCADA/EMS معرفی شده است. این پلتفرم SCADA، کاربردهای پیشرفته سیستم قدرت، رابط کاربر با visualization و situational awareness، و شبیه‌ساز آموزش اپراتور را دربر می‌گیرد. همان منبع، یکپارچگی با CIM، افزونگی کامل سیستم و قابلیت توسعه را ذکر می‌کند. [1]

در ادبیات ABB درباره شبکه توزیع، Network Manager با DMS نیز یکپارچه می‌شود. قابلیت‌های توصیف‌شده شامل انتقال status و analog از SCADA به DMS، ارسال supervisory control و manual override از DMS به SCADA، رابط کاربر یکپارچه و single sign-on یکپارچه است. [2]

**MicroSCADA X SYS600** در جایگاه SCADA و کنترل بلادرنگ پست‌های انتقال و توزیع قرار دارد. صفحه رسمی محصول، پایش و کنترل بلادرنگ تجهیزات اولیه و ثانویه، کنترل دستی و خودکار، تحلیل اغتشاش و پایش کیفیت توان را ذکر می‌کند. [3]

**MicroSCADA X DMS600** برای power process management در Network Control و Distribution Management معرفی شده و قابلیت SCADA ارائه می‌دهد. **MicroSCADA X Historian** یک مؤلفه تاریخی و گزارش‌گیری است، نه جایگزین لایه acquisition/control؛ صفحه رسمی می‌گوید داده فرایند اولیه را جمع‌آوری، آرشیو، بصری‌سازی و تحلیل می‌کند. [4] [5]

**COM600F** در سطح پست، هم‌زمان نقش HMI، communication gateway و automation platform را در یک تجهیز ایفا می‌کند. این محصول می‌تواند داده را از IEDها و تجهیزات قدیمی به سیستم‌های بالادستی مانند Network Control Center یا DCS بدهد و از بالادست فرمان بگیرد. [6]

**Symphony Plus SCADA** یک پلتفرم SCADA برای سامانه‌های جغرافیایی توزیع‌شده و صنعتی است. بروشور رسمی آن را پلتفرمی باز، انعطاف‌پذیر و مقیاس‌پذیر برای supervision، جمع‌آوری و تحلیل داده و گزارش‌گیری معرفی می‌کند. این محصول در سند حاضر به‌عنوان الگوی معماری SCADA صنعتی ذکر می‌شود، نه به‌عنوان بخش همان نصب Network Manager. [7]

### 2. معماری استقرار و مقیاس‌پذیری

Network Manager برای یک مرکز کنترل یکپارچه طراحی شده است. سند ABB از ترکیب SCADA، DMS، GIS، CIS، OMS، AMI، مدیریت خدمه و سامانه‌های کاری در مرکز عملیات سخن می‌گوید. در دیاگرام معماری، SCADA مسئول acquisition، sequence control، alarm/event management، network/device tagging و data warehousing است و با DMS، GIS، CIS و سامانه‌های کاری تبادل دارد. [2]

MicroSCADA X از چند سطح استقرار پشتیبانی می‌کند: SYS600 در مرکز یا پست، SYS600C به‌عنوان سامانه فشرده، DMS600 در مدیریت شبکه، Historian برای آرشیو و SDM600 برای داده‌های اغتشاش و امنیت. صفحه سبد MicroSCADA X بر اتصال داده دارایی به enterprise asset management و اتصال داده عملیاتی به مرکز کنترل تأکید می‌کند. [8]

COM600F الگوی edge/site gateway را نشان می‌دهد. این تجهیز در پست، داده چندین feeder و IED را جمع می‌کند، آن را به HMI و historian محلی می‌دهد و به سامانه بالادستی منتقل می‌کند. راهنمای محصول یک سناریوی معمول با ۳۰ تا ۸۰ feeder در یک نصب COM600F را ذکر می‌کند. این عدد ظرفیت تضمین‌شده برای کل تگ‌ها یا کاربران نیست و نباید به ۵۰۰ سایت تعمیم داده شود. [6]

Symphony Plus SCADA معماری single-node برای نصب کوچک و پیکربندی‌های large، multisystem و distributed را در بروشور رسمی ذکر می‌کند. همان سند از integration با سایت‌های remote، PLC، controller، سیستم‌های برق و intelligent device سخن می‌گوید. [7]

هیچ سند عمومی بررسی‌شده، ظرفیت معتبر و دقیق Network Manager یا MicroSCADA X را برای ۳۰۰٬۰۰۰ تگ، ۵۰۰ سایت، ۵۰۰ دستگاه یا ۵۰ کاربر همزمان منتشر نکرده است. بنابراین ادعای پشتیبانی این اعداد از روی تبلیغ «scalable» مجاز نیست.

### 3. High availability، redundancy، failover و recovery

اطلاعیه رسمی ABB برای Network Manager، **full system redundancy** را صریحاً ذکر می‌کند و آن را در پروژه National Grid با هدف سامانه transmission با availability بالا مرتبط می‌داند. [1]

در سبد MicroSCADA X، صفحه رسمی محصول پشتیبانی از redundant system servers و redundant communication را در نتایج محصول ذکر می‌کند. [9] این claim سطح قابلیت را نشان می‌دهد، اما سند عمومی بررسی‌شده جزئیات topology، active/standby یا active/active، زمان failover، همگام‌سازی state، RPO/RTO و روش recovery را ارائه نمی‌کند.

COM600F از ارتباط redundant و non-redundant مبتنی بر IEC 61850 و PRP/HSR در سناریوهای نصب پشتیبانی می‌کند. این موضوع redundancy شبکه/ارتباط است و به‌تنهایی معادل افزونگی کامل سرور SCADA یا historian نیست. [6]

برای طراحی قابل استفاده، الگوی ABB این است که افزونگی را در چند لایه جداگانه ببینیم: سرورهای control center، مسیرهای ارتباطی، gateway/site و شبکه پست. باید هر لایه failover، وضعیت فرمان‌های در حال اجرا، backlog ارتباطی، recovery historian و روش split-brain را به‌صورت تست‌پذیر تعریف کرد. مقادیر عددی failover و RPO/RTO از اسناد عمومی ABB استخراج نشد.

### 4. پروتکل‌ها و interoperability

COM600F به‌صورت مستند از IEC 61850 برای اتصال تجهیزات پست استفاده می‌کند و gateway بالادستی آن می‌تواند از IEC 60870-5-101/104، DNP3، Modbus و OPC استفاده کند. در راهنمای محصول، DNP3 هم به‌صورت TCP و هم serial در دیاگرام ارتباطی آمده است. [6]

در همان راهنما، OPC Client/Server، IEC 61850 client/proxy، SCL-based configuration و master/slave protocol components در معماری دیده می‌شود. این ساختار نشان می‌دهد که ABB در سطح gateway، تبدیل مدل و پروتکل را در کنار HMI، historian و logic processor قرار می‌دهد. [6]

MicroSCADA X SYS600 به‌صورت رسمی «گستره‌ای از پروتکل‌ها و interfaceهای استاندارد و de facto» را پشتیبانی می‌کند، اما صفحه عمومی فهرست کامل پروتکل‌ها را ارائه نمی‌دهد. [3] اسناد محصول ABB برای COM600، IEC 60870-5-101 Master و IEC 60870-5-104 Master/Slave را مستند کرده‌اند. [10] [11]

برای **IEC 60870-5-101** و **IEC 60870-5-104**، پشتیبانی در خانواده gateway/محصولات station automation مستند است. برای **DNP3** نیز پشتیبانی در COM600F به‌صورت صریح مستند است. [6]

برای **OPC**، COM600F هم OPC Client و هم OPC Server دارد و امکان اشتراک داده با سیستم‌های خارجی OPC-based را نشان می‌دهد. [6]

برای **OPC UA**، در منابع عمومی بررسی‌شده برای Network Manager یا SYS600 سند رسمی کافی برای ادعای پشتیبانی نسخه و نقش client/server پیدا نشد. برخی اسناد ABB برای محصولات دیگر مانند ZEE600 به OPC UA اشاره دارند، اما این claim نباید به Network Manager یا MicroSCADA X تعمیم داده شود.

برای **MQTT**، مدرک رسمی کافی برای پشتیبانی native در Network Manager، SYS600 یا COM600F پیدا نشد. نتیجه عملی این است که MQTT در معماری پروژه باید به‌عنوان adapter یا edge integration جداگانه ارزیابی شود، نه قابلیت تأییدشده این محصولات.

### 5. مدل داده، tag/device/asset و کیفیت داده

در معماری Network Manager، «status، analog، tags، alarms و device tagging» اجزای داده عملیاتی هستند و با GIS، CIS، DMS و سامانه‌های کاری تبادل می‌شوند. [2] Network Manager همچنین با CIM یکپارچه می‌شود. [1]

Symphony Plus SCADA یک الگوی object-oriented engineering دارد. مهندس می‌تواند object و property تعریف کند و هر شیء واقعی را با یک digital twin و سیگنال‌های مرتبط مدل کند. [7] این الگو برای پروژه هدف، جداسازی entityهای site، device، asset، point/tag، command و alarm را به‌جای یک جدول تخت tag پیشنهاد می‌کند.

COM600F داده IEDها، رله‌ها، meterها و تجهیزات legacy را از طریق مدل IEC 61850، SCL و connectivity package جمع می‌کند. در نتیجه، مدل داده در edge می‌تواند هم semantic مدل IEC 61850 و هم mapping برای IEC/DNP3/OPC داشته باشد. [6]

منبع عمومی بررسی‌شده، یک schema کامل برای tag شامل engineering unit، range، deadband، source timestamp، quality code، substitution، bad/stale و provenance منتشر نمی‌کند. همچنین قواعد data-quality validation در Network Manager و SYS600 به‌صورت کافی عمومی نشده است. پروژه هدف باید این metadata را مستقل و صریح تعریف کند.

### 6. جمع‌آوری، buffering، timestamp و storage تاریخی

Historian رسمی MicroSCADA X داده‌های فرایند اولیه را جمع‌آوری و در پایگاه‌داده‌ای برای آرشیو مقادیر در بازه‌های زمانی طولانی ذخیره می‌کند. صفحه محصول «صدها هزار مقدار» را ذکر می‌کند، اما نرخ نمونه‌برداری، retention، compression، partitioning و ظرفیت کل بر حسب tag یا زمان را اعلام نمی‌کند. [5]

Historian را می‌توان به سیستم در حال اجرای MicroSCADA X اضافه کرد و صفحه رسمی آن را بدون وقفه عملیاتی توصیف می‌کند. [5] این قابلیت برای فاز اول شبیه‌ساز RTU الگوی مناسبی برای جداکردن acquisition/control از historical query است.

COM600F historian محلی دارد و داده process را برای دسترسی به گذشته ثبت می‌کند. [6] در دیاگرام COM600F نیز time master، GPS/SNTP و historian محلی دیده می‌شود. [6] این الگو نشان می‌دهد timestamp باید در نزدیک‌ترین نقطه معتبر به منبع تولید شود و gateway باید زمان منبع را تا مرکز کنترل حفظ کند.

اسناد عمومی بررسی‌شده وجود buffering پایدار هنگام قطع ارتباط، store-and-forward، ترتیب‌دهی مجدد رویدادها، سیاست duplicate، کیفیت timestamp یا تضمین عدم از دست رفتن داده را برای Network Manager یا MicroSCADA X با جزئیات کافی تأیید نمی‌کنند. این‌ها برای شبیه‌ساز RTU و ۵۰۰ سایت، نیازهای مستقلی هستند.

### 7. Alarm، event و audit trail

Network Manager در دیاگرام معماری خود event and alarm management، sequence control و network/device tagging را در لایه SCADA دارد. [2]

Symphony Plus SCADA یک advanced alarm management system و consolidated alarm and event lists را به‌عنوان قابلیت عملیاتی ذکر می‌کند. [7]

COM600F شامل alarm و event lists، disturbance/fault record handling و historian است. در کنترل تجهیز، control dialog وضعیت reservation و interlocking را نشان می‌دهد و select-before-execute را برای جلوگیری از عملیات ناخواسته به‌کار می‌گیرد. [6]

برای **audit trail**، اسناد عمومی سطح محصول Network Manager و MicroSCADA X که بررسی شد، schema، immutable storage، export، retention یا پوشش دقیق رویدادهای login، تغییر configuration، acknowledge alarm و write command را ارائه نمی‌کند. وجود event list را نباید با audit trail حقوقی یا امنیتی یکسان دانست. طراحی پروژه باید audit event را جدا از process event ذخیره کند.

### 8. کنترل real-time و مدیریت command/write

Network Manager برای پایش و کنترل بلادرنگ شبکه و ارسال supervisory control و manual override در زنجیره DMS/SCADA معرفی شده است. [1] [2]

SYS600 کنترل دستی و خودکار تجهیزات اولیه و ثانویه را پشتیبانی می‌کند. [3]

COM600F در سطح پست monitoring و control را با Web HMI انجام می‌دهد. برای switching device، select-before-execute، reservation تک‌کاربره، interlocking condition و multiple-level control مستند شده است. [6] این‌ها الگوهای مهمی برای مدیریت فرمان هستند: احراز مجدد intent، کنترل هم‌زمانی اپراتورها، بررسی permissive/interlock، ثبت نتیجه و تفکیک command accepted از command executed.

منابع عمومی جزئیات صف فرمان، timeout، retry، idempotency، command correlation ID، two-person approval یا rollback را برای Network Manager منتشر نمی‌کنند. این موارد نباید از نام SCADA استنتاج شوند.

### 9. امنیت، RBAC و تفکیک سطح دسترسی

اطلاعیه Network Manager می‌گوید راهکار برای نیازهای امنیت سایبری و الزامات NERC CIP به‌کار گرفته شده است، اما این statement به‌تنهایی فهرست کنترل‌های محصول یا گواهی انطباق نیست. [1]

Symphony Plus SCADA وجود محیط عملیاتی امن و security built on IEC 62351-8 را در بروشور رسمی ذکر می‌کند. همچنین user privilege elevation when required را در عملیات remote آورده است. [7]

در COM600F، access control و substation security بخش مستقل محصول است. Web HMI، reservation کنترل و دسترسی عملیاتی در طراحی محصول دیده می‌شود. [6]

منابع عمومی بررسی‌شده، ماتریس کامل RBAC برای نقش‌هایی مانند viewer، operator، engineer، approver و administrator را برای Network Manager یا SYS600 ارائه نمی‌کنند. همچنین تفکیک site/region/device/tag، federation با LDAP/Active Directory، MFA، session timeout و approval workflow در این مجموعه اسناد به‌طور کامل تأیید نشده است. برای پروژه هدف باید authorization را در سطح action و scope تعریف کرد، نه فقط در سطح صفحه HMI.

### 10. API، SDK، extensibility و simulator/integration patterns

Network Manager یک operator-training simulator یکپارچه دارد. [1] این ویژگی برای تست سناریوی RTU، آموزش اپراتور و بررسی منطق alarm/control الگوی مهمی است، اما simulator مذکور با «شبیه‌ساز RTU برای فاز اول» یکسان نیست.

COM600F یک application environment برای توسعه وظایف سفارشی automation بر پایه IEC 61131-3 دارد. [6] همچنین logic processor از داده فرایندی رله‌ها برای توابع اتوماسیون سطح پست استفاده می‌کند. [6]

Symphony Plus SCADA اجازه تعریف object و property سفارشی را در engineering می‌دهد و با edge و cloud integration معرفی شده است. [7]

در منابع عمومی بررسی‌شده، API عمومی REST/GraphQL، SDK رسمی برای ساخت connector، قرارداد versioned برای event stream یا API کامل command/write برای Network Manager و MicroSCADA X پیدا نشد. OPC، IEC، DNP3 و SCL integration مستند هستند، اما «قابل اتصال بودن» معادل API توسعه‌دهنده نیست.

### 11. اعداد قابل اتکا و ارتباط با هدف پروژه

اعداد زیر مستند و محدود به همان زمینه منبع هستند:

| مقدار | معنای مستند | منبع |
|---|---|---|
| ۳۰ تا ۸۰ feeder | سناریوی معمول یک نصب COM600F در پست متوسط | [6] |
| صدها هزار مقدار | نوع مقیاس آرشیو Historian در بازه طولانی؛ نه ظرفیت قراردادی tag یا نرخ | [5] |
| ۷٬۵۰۰ نصب و بیش از ۵٬۰۰۰ کاربرد انرژی | ادعای بروشور Symphony Plus SCADA درباره installed base | [7] |
| ۳٫۴ میلیون مشتری | اندازه پروژه National Grid در اطلاعیه ABB؛ ظرفیت SCADA نیست | [1] |

برای ۳۰۰٬۰۰۰ tag، ۵۰۰ site، ۵۰۰ device و ۵۰ concurrent user، benchmark عمومی معتبر در اسناد بررسی‌شده وجود ندارد. sizing باید با نرخ تغییر tag، نرخ event، اندازه payload، retention، query concurrency، نرخ command و خرابی ارتباطی اندازه‌گیری شود.

## Architecture Lessons

1. **تفکیک مرکز کنترل، edge gateway و historian را حفظ کنید.** Network Manager و MicroSCADA X نشان می‌دهند که acquisition/control مرکز، gateway پست و historical analysis می‌توانند لایه‌های جدا باشند. برای فاز اول، RTU simulator را پشت همان adapter contract قرار دهید که بعداً به RTU واقعی متصل می‌شود.

2. **مدل داده را شیءمحور و سلسله‌مراتبی بسازید.** از الگوی object/property و digital twin در Symphony Plus و مدل‌های CIM/IEC 61850 استفاده کنید. حداقل hierarchy باید `site → device → asset → point/tag` باشد و command، alarm، event و quality metadata را به‌صورت first-class نگه دارد.

3. **پروتکل را از semantic model جدا کنید.** IEC 101/104، DNP3 و OPC نباید schema داخلی را تعیین کنند. برای هر point، mapping پروتکل، آدرس اصلی، کیفیت، timestamp منبع و provenance را نگه دارید.

4. **Timestamp و کیفیت را در acquisition تثبیت کنید.** از الگوی time master و GPS/SNTP در COM600F استفاده کنید. سه زمان را جدا کنید: source time، gateway receive time و server persist time. quality code، stale، substituted، communication-lost و out-of-order را قابل query کنید.

5. **فرمان را به‌صورت workflow ایمن مدل کنید.** select-before-execute، reservation، interlock و multiple-level control در COM600F برای پروژه هدف الگوی مستقیم هستند. command lifecycle باید شامل requested، authorized، sent، acknowledged، executed، failed و expired باشد.

6. **فرایند event و audit را از alarm جدا کنید.** alarm برای وضعیت عملیاتی است؛ event برای chronology فرایند است؛ audit برای accountability کاربر و تغییرات سامانه است. هر سه باید retention، query و export مستقل داشته باشند.

7. **افزونگی را per-layer و قابل‌آزمون طراحی کنید.** full system redundancy در Network Manager و redundant server/communication در MicroSCADA X ایده اصلی را تأیید می‌کنند. در طراحی خود، failover acquisition، control state، historian، message queue، identity service و network path را جداگانه تست کنید.

8. **برای ۵۰۰ سایت، اتصال را partition کنید.** به‌جای یک connection manager تک‌پردازه، سایت‌ها را در shard یا workerهای مستقل گروه‌بندی کنید. reconnect با backoff، bounded queue، store-and-forward و replay باید per-site باشد تا خرابی یک لینک کل سیستم را متوقف نکند.

9. **شبیه‌ساز را به سناریو و کیفیت متصل کنید.** simulator باید تغییر مقدار، SOE با timestamp، قطع ارتباط، کیفیت bad/stale، delayed event، duplicate و command response را تولید کند. وجود operator-training simulator در Network Manager، ارزش تست سناریومحور را نشان می‌دهد، اما جزئیات آن برای reuse منتشر نشده است.

10. **آنچه نباید تقلید شود، ابهام در ظرفیت‌سنجی است.** عبارت‌هایی مانند scalable، hundreds of thousands و large distributed configuration برای sizing پروژه کافی نیستند. برای ۳۰۰٬۰۰۰ tag و ۵۰ کاربر، load test، failure test و retention test با داده شبیه‌ساز لازم است.

11. **آنچه نباید تقلید شود، اتکای صرف به HMI و پروتکل است.** وجود HMI، OPC یا IEC 104 به‌تنهایی مدل authorization، audit، data quality، recovery و API را حل نمی‌کند. این قراردادها باید در محصول داخلی صریح و versioned باشند.

12. **MQTT را بدون سند محصولی در هسته SCADA فرض نکنید.** اگر فازهای بعدی به MQTT نیاز دارند، broker و adapter امن، mapping، QoS، retained message، ordering و قطع/وصل را به‌عنوان جزء مستقل ارزیابی کنید.

## Risks/Unknowns

- ظرفیت قراردادی و benchmark رسمی برای ۳۰۰٬۰۰۰ tag، ۵۰۰ site، ۵۰۰ device و ۵۰ کاربر همزمان در منابع عمومی بررسی‌شده مشخص نیست.
- جزئیات active/standby یا active/active، state replication، split-brain protection، failover time، RPO، RTO و disaster recovery عمومی نشده است.
- وجود و سطح پشتیبانی native از MQTT در Network Manager، SYS600 و COM600F تأیید نشد.
- برای OPC UA، منبع عمومی کافی برای نقش client/server و نسخه پشتیبانی‌شده در محصولات هدف تأیید نشد؛ references به OPC در COM600F را نباید خودکار OPC UA دانست.
- schema کامل tag/device/asset، کیفیت داده، deadband، substitution، stale و provenance عمومی منتشر نشده است.
- buffering پایدار، store-and-forward، replay، duplicate suppression، ordering و حفظ source timestamp در قطع ارتباط به‌صورت کامل مستند نشده است.
- وجود alarm/event مستند است، اما audit trail محصولی با جزئیات retention، immutability، export و پوشش تغییرات configuration و command عمومی نشده است.
- RBAC، دامنه دسترسی per-site/per-device، LDAP/AD، MFA، session control و two-person approval در منابع عمومی بررسی‌شده کامل نیست.
- API عمومی، SDK توسعه connector، event streaming و API versioning برای Network Manager و MicroSCADA X در منابع عمومی تأیید نشد.
- تاریخچه و نام‌گذاری محصولات ABB و Hitachi Energy ممکن است به نسخه، منطقه و قرارداد بستگی داشته باشد. ارزیابی خرید یا طراحی باید با documentation همان release و ماتریس feature رسمی فروشنده انجام شود.

## Sources

[1]: https://new.abb.com/news/detail/46105/abb-network-management-solution-to-help-enhance-reliability-of-power-supplies-in-the-us "ABB network management solution to help enhance reliability of power supplies in the US"

[2]: https://library.e.abb.com/public/461c2ae39130ceafc125762d0047f01f/45-49%203M901_ENG72dpi.pdf "Network management for smart grids"

[3]: https://www.hitachienergy.com/products-and-solutions/substation-automation-protection-and-control/products/microscada-x/scada--microscada-x-sys600 "MicroSCADA X SYS600"

[4]: https://www.hitachienergy.com/products-and-solutions/substation-automation-protection-and-control/products/microscada-x "MicroSCADA X Software Suite"

[5]: https://www.hitachienergy.com/products-and-solutions/substation-automation-protection-and-control/products/microscada-x/microscadaxhistorian "MicroSCADA X Historian"

[6]: https://search.abb.com/library/Download.aspx?DocumentID=1VAC456802-PG&LanguageCode=en&DocumentPartId=&Action=Launch "COM600F Distribution automation controller product guide"

[7]: https://library.e.abb.com/public/7599778500f946749483eaafb18373e9/7PAA002749_en_A_ABB_Symphony_Plus_SCADA_-_Overview_Brochure.pdf "ABB Ability Symphony Plus SCADA overview brochure"

[8]: https://new.abb.com/network-management/network-management/sdm600 "MicroSCADA X Software Suite and SDM600"

[9]: https://www.hitachienergy.com/products-and-solutions/substation-automation-protection-and-control/products/microscada-x "MicroSCADA X product family"

[10]: https://library.e.abb.com/public/618c5265bd8513c1c1257b1300568eec/COM600_3.5_IEC_60870-5-101_Master_OPC_usg_756703_ENc.pdf "IEC 60870-5-101 Master (OPC) User's Manual"

[11]: https://library.e.abb.com/public/fcbf64af3e2fdc60c1257b130056cc52/COM600_3.5_IEC_60870-5-104_Slave_OPC_usg_755384_ENk.pdf "IEC 60870-5-104 Slave (OPC) User's Manual"
