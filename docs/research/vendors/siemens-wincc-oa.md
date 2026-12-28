# بررسی مستقل SIMATIC WinCC Open Architecture (WinCC OA)

WinCC OA یک چارچوب SCADA مستقل از فروشنده و پلتفرم برای سامانه‌های بزرگ و پیچیده است. جایگاه مستند آن، نظارت و کنترل فرایند با امکان سفارشی‌سازی، توزیع بار، آرشیو، آلارم و افزونگی است؛ مستندات بررسی‌شده آن را به‌عنوان DCS یا EMS تخصصی معرفی نمی‌کنند. [1] [2]

## Scope

این بررسی بر مستندات رسمی Siemens و مستندات رسمی WinCC OA متمرکز است. هدف، استخراج الگوهای معماری قابل استفاده برای سامانه SCADA برق با 500 سایت، 500 دستگاه، حداکثر 300,000 تگ و 50 کاربر همزمان است. این متن ارزیابی قابلیت‌های مستند محصول است و طراحی نهایی پروژه یا تضمین ظرفیت آن نیست.

تمرکز بررسی شامل جایگاه محصول، معماری استقرار، مقیاس‌پذیری، افزونگی و بازیابی، پروتکل‌های برق و OT، مدل داده و کیفیت، جمع‌آوری و تاریخچه، آلارم و رویداد، کنترل و فرمان، امنیت، API و شبیه‌ساز است. قیمت، رتبه‌بندی تجاری و مقایسه با محصولات دیگر خارج از محدوده است.

## Verified Findings

### 1. حوزه واقعی محصول

Siemens WinCC OA را یک SCADA مستقل از فروشنده و پلتفرم برای کاربردهای بزرگ، پیچیده و سفارشی معرفی می‌کند. محصول از Windows و Linux و نیز رابط‌های وب، iOS و Android پشتیبانی می‌کند. [1]

در مشخصات فنی V3.18، WinCC OA در خانواده SIMATIC و به‌صراحت به‌عنوان «SIMATIC SCADA system» معرفی شده است. همان سند، تاریخچه، آلارم، گزارش، درایورهای OT و کنترل را در یک پلتفرم جمع می‌کند. [2]

WinCC OA را می‌توان از نظر کارکردی ترکیب SCADA با historian/archiver، alarm and event management، visualization، reporting و integration دانست. مستندات از RDB، ValueArchive و NextGen Archiver نام می‌برند؛ بنابراین historian در اینجا یک زیرسامانه آرشیو در SCADA است، نه هویت مستقل محصول. [3]

در منابع بررسی‌شده، WinCC OA به‌عنوان DCS فرایندی یا EMS تخصصی شبکه برق تعریف نشده است. برای یک EMS باید قابلیت‌های خاصی مانند state estimation، topology processing، power-flow، AGC یا مدل‌های تخصصی بازار برق جداگانه احراز شوند؛ این قابلیت‌ها در منابع رسمی بررسی‌شده تأیید نشدند.

### 2. معماری استقرار و مقیاس‌پذیری

معماری محصول client-server و مبتنی بر فرایندهای جداگانه‌ای به نام manager است. Event Manager مرکز ارتباطات کنترل سیستم است و Data Manager وظایف مدیریت داده را بر عهده دارد. هر manager برای مقداردهی اولیه به Data Manager و سپس برای تبادل پیام به Event Manager متصل می‌شود. [8]

مستند فنی V3.18 از توزیع بار روی چند رایانه، multi-server distributed systems، محیط‌های ناهمگون، multi-user operation، چند درایور روی یک سرور و پشتیبانی از محیط مجازی و Docker یاد می‌کند. [2]

همان سند برای V3.18 «بیش از 10 میلیون tag» و «2,048 server» را به‌عنوان سقف معماری اعلام می‌کند. این اعداد، ظرفیت مستند یک نسخه و محصول هستند و به پیکربندی سخت‌افزار، نرخ تغییر، تعداد اتصالات، نوع درایور، تاریخچه، آلارم و طراحی شبکه پروژه نگاشت نشده‌اند. برای هدف 300,000 تگ و 50 کاربر، این عدد از نظر اسمی زیر سقف اعلامی است، اما پذیرش ظرفیت فقط با benchmark و FAT/SAT معتبر است. [2]

یک الگوی قابل استفاده، جداسازی لایه‌ها و توزیع managerهاست: درایورهای سایت/RTU، منطق و پردازش رویداد، رابط‌های کاربری، آرشیو و سرویس‌های شمال‌گرا را می‌توان بر اساس بار و دامنه خرابی روی گره‌های جدا قرار داد. مستندات ظرفیت جداگانه‌ای برای 500 سایت، 500 دستگاه یا 50 کاربر همزمان ارائه نمی‌کنند.

### 3. High Availability، redundancy، failover و recovery

WinCC OA از Hot Standby، تعویض خودکار client، recovery خودکار، همگام‌سازی تصویر فرایند و تاریخچه، شبکه‌های LAN افزونه و Disaster Recovery System پشتیبانی می‌کند. DRS در مشخصات V3.18 به‌صورت 2×2 redundancy، یعنی یک جفت Hot Standby دوم، توصیف شده است. [2]

در افزونگی فعال/غیرفعال، سوئیچ می‌تواند با تغییر دستی، تغییر وضعیت خطا، قطع شبکه یا خرابی کامل سرور رخ دهد. زمان تشخیص به تنظیمات error-state و timeout سازوکار alive وابسته است. مستند رسمی حداقل پیشنهادی aliveTimeout را 3 ثانیه ذکر می‌کند، اما هشدار می‌دهد که شبکه کند یا ناپایدار می‌تواند timeout کوتاه را به تشخیص اشتباه منجر کند. [4]

در recovery، Event Manager داده‌های لازم برای ارسال به Data Manager را buffer می‌کند؛ خواندن اطلاعات جاری و پیام‌های hotlink در طول بخشی از recovery ادامه دارد، اما درخواست‌های تاریخی در active recovery ممکن نیست. پایگاه داده و فایل‌های تغییرکرده با فهرست و checksum مقایسه و منتقل می‌شوند و در پایان داده‌های bufferشده همگام می‌شوند. [4]

برای NGA و PostgreSQL، معماری High Availability مبتنی بر Patroni و etcd است. در خرابی Primary، Standby پس از انقضای توکن رهبری آن را تشخیص می‌دهد، PostgreSQL را promote می‌کند و backendها برای اتصال مجدد تلاش می‌کنند. مستندات زمان پیش‌فرض تشخیص را حدود 15 تا 20 ثانیه بیان می‌کنند و می‌گویند buffering از دست رفتن داده‌های مقصد آرشیو را در failover جلوگیری می‌کند. [9]

این قابلیت‌ها الگوی مناسبی برای active/passive کنترل، DRS جغرافیایی، همگام‌سازی تاریخچه و آزمون بازیابی هستند. زمان واقعی failover، RPO/RTO عملی، حداکثر backlog و رفتار دقیق هر driver باید برای پروژه جداگانه اندازه‌گیری شود.

### 4. پروتکل‌ها و اتصال به RTU

مستند رسمی IEC Driver پشتیبانی از IEC 60870-5-104 روی TCP/IP و IEC 60870-5-101 روی اتصال سریال را تأیید می‌کند. IEC 101 در حالت balanced و unbalanced مستند شده، اما فقط Master mode پشتیبانی می‌شود و Slave mode پشتیبانی نمی‌شود. [5]

برای IEC، آدرس‌دهی از Type، Common Address و Information Object Address تشکیل می‌شود. اتصال‌ها و فهرست آدرس‌های مجاز جداگانه پیکربندی می‌شوند و فهرست global برای اتصال‌های افزونه قابل استفاده است. مستندات تأکید می‌کنند که خود شناسه IEC برای تضمین interoperability کافی نیست و باید توابع پشتیبانی‌شده دقیقاً مقایسه شوند. [5]

مشخصات فنی V3.18، DNP3، IEC 60870-5-101/104، IEC 61850، IEC 61400، OPC UA، MQTT، Modbus، Ethernet/IP و چندین اتصال SIMATIC را در فهرست درایورها می‌آورد. [2] مستند DNP3 نیز استفاده از driver در سامانه افزونه را ممکن می‌داند، مشروط به اینکه outstation دو اتصال مستقل و هم‌ارز را اجازه دهد. [12]

مستند MQTT، driver را یک MQTT client معرفی می‌کند که می‌تواند به broker متصل شود، publish و subscribe انجام دهد. بنابراین MQTT در WinCC OA برای اتصال broker و northbound/southbound integration قابل استفاده است، اما semantics، QoS، retained messages، ordering، deduplication و store-and-forward باید برای پروژه صریحاً طراحی و آزمون شوند. [11]

مشخصات V3.18، OPC UA را برای DA، AC و HA در نقش Client و Server فهرست می‌کند و از OPC UA method support و mapping شدت آلارم WinCC OA به OPC UA یاد می‌کند. [2] صفحه رسمی Siemens نیز OPC UA و MQTT را در کنار IEC 104 از قابلیت‌های رابط معرفی می‌کند. [1]

برای فاز اول، Simulator Driver داخلی می‌تواند بدون اتصال به peripheral، مانند یک driver داده‌های خودکار تولید کند و آنها را به Event Manager تحویل دهد. سناریو از طریق simulation file، آدرس datapoint و manager شبیه‌ساز اجرا می‌شود. [6] این شبیه‌ساز برای تست مسیر datapoint، آلارم، UI و archive مفید است؛ برای اثبات رفتار دقیق IEC-104/DNP3 در برابر RTU واقعی کافی نیست.

### 5. مدل داده، tag/device/asset و کیفیت

WinCC OA به‌جای الزام یک تگ مستقل برای هر متغیر، datapointهای ساختاریافته و device-oriented دارد. هر datapoint type نقش template یک کلاس دستگاه را دارد و هر datapoint یک نمونه دستگاه یا ترکیب منطقی اطلاعات است. عناصر برگ درخت، متغیرهای فرایندی را نگه می‌دارند و ساختار می‌تواند چندسطحی باشد. [7] [10]

این مدل برای SCADA برق امکان تعریف template برای Site، RTU، feeder، breaker، measurement و command را فراهم می‌کند. در خود WinCC OA، datapoint لزوماً معادل asset فیزیکی نیست؛ می‌تواند یک device واقعی یا ترکیب منطقی اطلاعات باشد. نگاشت asset business، site hierarchy و شناسه‌های خارجی باید در قرارداد نام‌گذاری و metadata پروژه تعریف شود.

هر datapoint element علاوه بر value، ویژگی‌های Time، Quality و Origin را در process image دارد. WinCC OA بین original value و online value فرق می‌گذارد؛ write روی original value انجام می‌شود و در صورت invalid بودن، online value می‌تواند substitute value باشد. [7]

برای کیفیت، IEC Driver صفحه‌ای برای quality identification و نگاشت quality bits به status bits دارد. [5] این الگو برای تفکیک کیفیت ارتباط، validity، substituted، bad و source timestamp قابل استفاده است، اما نگاشت نهایی quality codeهای RTU و IEC به مدل کیفیت پروژه باید مستند شود.

### 6. جمع‌آوری، buffering، timestamp و ذخیره‌سازی تاریخی

WinCC OA از جمع‌آوری event-driven یا cyclic polling پشتیبانی می‌کند و مشخصات فنی از peripheral timestamps نام می‌برد. [2] مستندات datapoint می‌گویند original value، source time و همه status bits هنگام archive ذخیره می‌شوند. [3]

سه مسیر آرشیو در مستندات فعلی معرفی شده است: standard archiving بر پایه RAIMA/HDB، RDB archiving و NGA. ValueArchive برای نصب‌های کوچک و مستقل و RDB برای سامانه‌های بزرگ و شبکه‌ای توصیف شده است. NGA رویدادهای تغییر مقدار و alarm را ذخیره می‌کند، رابط خواندن تاریخی سازگار با APIهای موجود دارد، امکان backend سفارشی و چند backend را فراهم می‌کند و PostgreSQL، InfluxDB و MS SQL را پشتیبانی می‌کند. [13]

NGA buffering، backend database، نگهداری و backup/restore را در سطحی از پلتفرم پوشش می‌دهد. در HA پایگاه داده، WAL فایل‌ها برای catch-up standby حفظ می‌شوند. اگر WAL لازم حذف شده باشد، recovery خودکار ممکن نیست و full base backup و مداخله دستی لازم است. [9]

برای سامانه 300,000 تگی، انتخاب archive group، نرخ نمونه‌برداری، deadband، retention، partitioning، فشرده‌سازی، ظرفیت WAL، دیسک و مسیر historical query باید با نرخ تغییر واقعی آزمایش شود. منبع رسمی ظرفیت عددی برای writes-per-second، حجم ذخیره‌سازی یا retention در این مقیاس ارائه نمی‌کند.

### 7. Alarm، event و audit trail

مشخصات V3.18، alarm class قابل تعریف و 255 اولویت را ذکر می‌کند و در بخش reporting، alarm و audit trail را فهرست می‌کند. [2] آرشیو WinCC OA می‌تواند value changes و alarm instances را بر اساس timestamp ذخیره و query کند. [13]

User Administration امکان تعریف user، group و permission را دارد. Authorization concept، پنج سطح authorization پیش‌فرض را برای گروه‌ها توضیح می‌دهد و برای datapoint config از مجوز read/write با `_auth` پشتیبانی می‌کند. [14] [15]

Audit Trail panel تغییرات کاربر را با اینکه چه کسی، چه چیزی و چه زمانی تغییر کرده ثبت می‌کند. این قابلیت برای کنترل تغییرات، acknowledgement و command audit مفید است. [16]

برای طراحی برق باید alarm philosophy، priority mapping، shelving/suppression، flood handling، acknowledgement، sequence-of-events و retention به‌عنوان الزامات مستقل تعریف شوند. منابع بررسی‌شده جزئیات عددی عملکرد alarm burst یا تضمین sequence-of-events در هر driver را ارائه نمی‌کنند.

### 8. کنترل real-time و مدیریت command/write

WinCC OA برای کنترل و write از datapoint model، CTRL/API و driverها استفاده می‌کند. مستند datapoint می‌گوید active write operation مستقیماً روی original value انجام می‌شود. [7] Authorization concept امکان کنترل عمومی read/write و مجوز اختصاصی برای configهای datapoint را توضیح می‌دهد. [15]

در IEC 101/104، driver برای ارتباط telecontrol و آدرس‌دهی commandها وجود دارد؛ در IEC 101 حالت Master پشتیبانی می‌شود. [5] در یک سیستم توزیع‌شده، مستندات افزونگی هشدار می‌دهند که فقط یک Event Manager باید dpSet را به سامانه خارجی forward کند تا command دوبار اجرا نشود. [17]

WinCC OA را باید supervisory control دانست. منابع بررسی‌شده تضمین deterministic hard real-time، interlocking ایمنی، two-step select-before-operate برای همه درایورها یا end-to-end command confirmation مشترک را ارائه نمی‌کنند. این موارد باید در لایه کنترل/RTU و specification driverها جداگانه بررسی شوند.

### 9. امنیت، RBAC و تفکیک سطح دسترسی

مستندات رسمی user/group profile و permission را ارائه می‌کنند. دسترسی‌ها با گروه‌ها، authorization bits و `_auth` برای datapoint config کنترل می‌شوند. [14] [15]

مشخصات V3.18 از IEC 62443-4-2 certification، IP blacklist، SSL encryption ارتباط managerها، certificate-specific encryption، رمزنگاری panel/script/library و TLS gateway نام می‌برد. [2] صفحه مستندات امنیتی همچنین security events و continuous monitoring برای خواندن و اعتبارسنجی logها را معرفی می‌کند. [18]

برای معماری برق، RBAC باید حداقل به نقش‌های مشاهده، acknowledgement، operator command، engineer/configuration، historian/reporting و security administration تفکیک شود. تفکیک سایت/فیدر/ناحیه باید با view و datapoint authorization طراحی و با تست negative authorization اثبات شود. جزئیات کامل اتصال به AD/LDAP/OIDC، MFA و مدل عمیق multi-tenant در منابع این بررسی برای نتیجه‌گیری قطعی پوشش نیافت.

### 10. API، SDK، extensibility و integration pattern

WinCC OA API امکان افزودن managerهای سفارشی را فراهم می‌کند. managerهای API با پروتکل WinCC OA با سیستم ارتباط می‌گیرند؛ Event Manager مرکز ارتباطات و Data Manager مسئول مدیریت داده است. API عمدتاً C++ و مبتنی بر class/includeهای نصب‌شده است و custom manager باید برای نسخه جدید دوباره compile شود. [8]

NGA interface برای backendهای سفارشی فراهم می‌کند و WinCC OA علاوه بر APIهای داخلی، driverهای اضافی را از طریق C++ API یا بنا بر درخواست ارائه می‌کند. [2] [13]

الگوی قابل استفاده برای پروژه، قراردادن adapterهای RTU و simulator پشت driver/manager، استانداردسازی datapoint typeها و قراردادن northbound integration پشت OPC UA/MQTT/API است. رابط C++ وابستگی نسخه‌ای و هزینه نگهداشت دارد؛ بنابراین باید version pinning، قرارداد پیام، observability و تست regression در lifecycle تعریف شود.

### 11. اعداد ظرفیت و تناسب با هدف پروژه

عدد رسمی بررسی‌شده برای معماری V3.18، بیش از 10 میلیون tag و 2,048 سرور است. [2] این عدد از نظر اسمی با 300,000 تگ هدف فاصله دارد، اما سند آن را به الگوی خاص 500 سایت، 500 دستگاه، نرخ تغییر، تعداد archive writes یا 50 کاربر همزمان تفکیک نمی‌کند.

در نتیجه، WinCC OA از نظر معماری کاندید قابل بررسی برای فاز شبیه‌ساز و توسعه تدریجی است، اما ظرفیت هدف پروژه از منابع عمومی قابل تضمین نیست. معیار پذیرش باید با بار واقعی شامل نرخ telemetry، burst آلارم، همزمانی historical query، failover، recovery، command burst و تعداد sessionهای UI سنجیده شود.

## Architecture Lessons

1. **مدل device-oriented و template inheritance:** مدل datapoint type/instance برای کاهش کار مهندسی و یکسان‌سازی ساختار RTU، سایت و تجهیز مناسب است. templateها را versioned نگه دارید و تغییر schema را migration کنترل‌شده کنید.

2. **تفکیک managerها و scale-out:** جریان ارتباط، event processing، UI و archive را از ابتدا به حوزه‌های بار و خرابی تفکیک کنید. یک سرور مرکزی بزرگ، مزیت توزیع‌پذیری را از بین می‌برد.

3. **جداسازی process image از historical backend:** original value، source timestamp، quality و alarm/event را در مدل اصلی حفظ کنید و backend تاریخی را بر اساس workload انتخاب کنید.

4. **افزونگی چندسطحی:** افزونگی SCADA، افزونگی اتصال field، افزونگی database و DRS را به‌صورت لایه‌های مستقل آزمون کنید. «فعال بودن standby» به‌تنهایی RPO/RTO را مشخص نمی‌کند.

5. **حفاظت در برابر duplicate command:** در معماری distributed، یک نقطه مسئول ارسال command به external system باشد. idempotency، command ID، timeout، confirmation و audit را در قرارداد کنترل وارد کنید.

6. **فاز اول شبیه‌ساز:** Simulator Driver را برای تست end-to-end datapoint، quality، archive، alarm و UI به‌کار ببرید. برای تست پروتکل و رفتار RTU، یک harness مستقل IEC-104/DNP3 با timestamp و failure injection لازم است.

7. **تست ظرفیت بر اساس نرخ تغییر:** تعداد tag معیار کافی نیست. نرخ change، نمونه‌برداری، burst، تعداد connection، archive write، historical query و UI subscription را پارامترهای اصلی benchmark قرار دهید.

### ویژگی‌هایی که نباید بدون تطبیق تقلید شوند

- **ادعای سقف tag/server:** عدد محصول را به ظرفیت پروژه تبدیل نکنید؛ به workload و topology واقعی benchmark نیاز است.
- **Timeout پیش‌فرض یا حداقل پیشنهادی:** timeout سه‌ثانیه‌ای برای هر شبکه مناسب نیست و باید با latency، jitter و false failover آزمون شود. [4]
- **اعتماد به online value به‌جای original/source value:** substitute value می‌تواند برای نمایش مفید باشد، اما برای historian و تحلیل کیفیت باید original، source time و status حفظ شود. [7]
- **اتکای کامل به GUI و C++ API نسخه‌محور:** engineering و integration باید قرارداد، export/import، migration و تست خودکار داشته باشد.
- **تلقی SCADA به‌عنوان EMS یا safety controller:** منطق تخصصی EMS، interlocking و ایمنی را بدون سند محصول در WinCC OA فرض نکنید.
- **فقدان طراحی retention و recovery:** archive و WAL بدون policy ظرفیت، backup، restore و سناریوی WAL gap، recovery قابل اتکا ایجاد نمی‌کنند. [9]

## Risks/Unknowns

- ظرفیت واقعی برای 300,000 تگ، 500 سایت، 500 دستگاه و 50 کاربر همزمان در مستندات عمومی به‌صورت workload-specific منتشر نشده است.
- نرخ مجاز تغییر، تعداد connection همزمان، archive writes/s، alarm burst، historical query concurrency و مصرف CPU/RAM/disk به تفکیک نسخه و driver مشخص نیست.
- زمان end-to-end از timestamp RTU تا process image، archive commit و نمایش UI به توپولوژی و تنظیمات بستگی دارد و عدد عمومی قابل اتکا پیدا نشد.
- جزئیات تضمین sequence-of-events، clock synchronization، کیفیت timestamp در همه driverها و رفتار out-of-order باید برای IEC/DNP3/OPC UA/MQTT جداگانه آزمون شود.
- WinCC OA IEC 101 فقط Master mode را پشتیبانی می‌کند؛ اگر پروژه به Slave mode نیاز داشته باشد، این یک محدودیت مستقیم است. [5]
- جزئیات کامل RBAC دامنه‌ای، AD/LDAP/OIDC، MFA و multi-tenancy در منابع بررسی‌شده برای تأیید کافی نبود.
- semantics دقیق MQTT شامل QoS، retained message، ordering، reconnect، replay و deduplication باید از مستند همان نسخه و تست عملی استخراج شود.
- رفتار command برای select-before-operate، interlocking، cancellation، duplicate suppression و confirmation بین driverهای مختلف یکسان فرض نمی‌شود.
- failover database در NGA به WAL retention و سلامت cluster وابسته است؛ حذف WAL لازم recovery خودکار را ناممکن می‌کند. [9]
- فهرست قابلیت‌ها در brochure V3.18 است؛ نسخه هدف، license/optionها و تفاوت مستندات نسخه نصب باید پیش از تصمیم فنی قفل شوند.

## Sources

[1]: https://www.siemens.com/en-us/products/simatic-wincc/open-architecture/ "SIMATIC WinCC Open Architecture | Siemens"
[2]: https://assets.new.siemens.com/siemens/assets/api/uuid:2cf67d67-4452-40aa-bbc3-1eef7b469bd8/technical-product-description-wincc-oa-v3-18-en.pdf "Technical Product Description WinCC Open Architecture V3.18"
[3]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/NGA/topics/nga_basics.html "NextGen Archiver (NGA)"
[4]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/Redundancy/redu_notes.html "Redundancy Notes and Recommendations"
[5]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/Treiber_IEC/iec_basics.html "IEC 60870-5 Driver"
[6]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/Treiber_Simulator/Treiber_Simulator.html "Simulator Driver"
[7]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/GettingStarted/GettingStarted-27.html "Datapoints as bearer of information"
[8]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/API/topics/API-01.html "API Manager"
[9]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/nga_patroni/topics/nga_patroni_installation_failover_recovery_scen.html "Failover and Recovery Scenarios"
[10]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/GettingStarted/GettingStarted-12.html "Datapoint Concept, Process Image"
[11]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/Treiber_MQTT/mqtt_basics.html "MQTT"
[12]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/Treiber_DNP3/dnp3_basics.html "DNP3 Driver"
[13]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/Referenz_PARA/Referenz_PARA-11.html "_archive (Archiving)"
[14]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/UserAdmin/user_admin_basics_2.html "User Administration"
[15]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/Referenz_PARA/wccoa_authorization_concept.html "WinCC OA Authorization Concept"
[16]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/UserAdmin/UserAdmin-07.html "Audit Trail panel"
[17]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/Redundancy/redundancy.html "Redundancy"
[18]: https://www.winccoa.com/documentation/WinCCOA/latest/en_US/continuous_monitoring/topics/cm_configuration.html "Security Event Logging Configuration"
