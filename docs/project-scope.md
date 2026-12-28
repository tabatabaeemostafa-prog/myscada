# محدوده و نقشه راه پروژه SCADA مرکزی برق

## وضعیت سند

- وضعیت: نسخه اولیه مبنای معماری و توسعه
- نوع سامانه: Centralized Electrical SCADA
- حوزه: پایش و کنترل نظارتی شبکه برق
- استقرار: On-premises در شبکه صنعتی
- Cloud: خارج از محدوده فازهای فعلی
- فاز صفر: دریافت یک Signal و نمایش لحظه‌ای مقدار آن در Console با IEC 60870-5-104
- مرجع تحقیق معماری: `docs/research/comparison-matrix.md`

این سند محدوده محصول، نیازمندی‌های سطح بالا، مرزهای معماری و نقشه راه را تعیین می‌کند. این سند طراحی تفصیلی، sizing نهایی یا تأییدیه ایمنی عملیاتی نیست.

---

## تصمیم فناوری پایه

تمام اجزای پروژه فعلاً با **C# و .NET** توسعه داده می‌شوند؛ شامل RTU Simulator، IEC 60870-5-104 Adapter، Acquisition، Real-Time State، سرویس‌های ASP.NET Core، API، ابزارهای Engineering/Admin و تست‌ها. Go و Rust در این مرحله وارد کدبیس نمی‌شوند.

این تصمیم به دلیل توسعه عمده پروژه توسط AI Agent اتخاذ شده است: یکپارچگی زبان و Runtime، کاهش قراردادهای بین‌زبانی، Build و Deployment ساده‌تر، تست و Debug یکپارچه و کاهش خطاهای Integration. اگر Load Test واقعی یک گلوگاه مشخص در یک جزء نشان دهد، استفاده از زبان دیگر فقط با ADR مستقل و برای همان جزء بررسی خواهد شد.

جزئیات این تصمیم در `docs/decisions/ADR-0001-csharp-dotnet-unified-stack.md` ثبت شده است.

---

## 1. تصمیم معماری اصلی

محصول هدف یک **SCADA مرکزی برای شبکه برق** است. این محصول جایگزین DCS، PLC، RTU، رله حفاظتی یا safety controller نیست.

معماری مفهومی:

```text
RTU / PLC / DCS / IED
        |
        |  IEC 60870-5-104 در فاز صفر؛ پروتکل‌های دیگر در فازهای بعدی
        v
Protocol Adapters and Site Connections
        v
Canonical Ingestion and Data Quality
        v
Central Real-Time State Store
        +-----------------------+
        |                       |
        v                       v
Historian / Event Store     Alarm and Event Engine
        |                       |
        +-----------+-----------+
                    v
          Central API and HMI
                    v
       Operator / Engineer Clients
```

در نسخه‌های آینده می‌توان برای افزایش تحمل قطعی WAN از gateway یا buffer نزدیک سایت استفاده کرد، اما مرجع عملیاتی و کنترل نظارتی در این پروژه مرکزی باقی می‌ماند. برای ارتباط بین مراکز کنترل نیز یک لایه مستقل **Inter-Control-Center Adapter** با پشتیبانی آتی از TASE.2/ICCP در نظر گرفته می‌شود؛ این لایه با Adapterهای field مانند IEC 104 یکی نیست.

### 1.2 راهبرد GUI و محیط‌های کاربری

با توجه به الگوی محصولات مطرح SCADA برق، دو محیط کاربری مکمل تعریف می‌شود:

1. **Engineering/Admin Desktop** برای مهندس سیستم و مدیر سامانه؛ قابل اجرا روی Windows یا Linux و مسئول تعریف ساختار پست، سیگنال‌ها، تجهیزات و ارتباط‌ها، ترسیم و ویرایش SLD، نگاشت Pointها به نمادها، تنظیم Alarm/Event، Commissioning، عیب‌یابی و مدیریت کاربران.
2. **Web Operator Client** برای اپراتور؛ مسئول نمایش وضعیت زنده، SLD عملیاتی، تغییرات نقاط، Alarm/Event، وضعیت ارتباط و در مراحل بعدی عملیات کنترل‌شده بر اساس مجوز.

این دو محیط نباید دو مدل داده مستقل ایجاد کنند. هر دو باید از API، مدل canonical، configuration version، RBAC و audit مرکزی استفاده کنند. نسخه Desktop برای مهندسی و پیکربندی کامل‌تر است؛ نسخه Web برای دسترسی عملیاتی کنترل‌شده و چندکاربره طراحی می‌شود.

در فاز صفر هیچ UI خاصی لازم نیست و نمایش Console کافی است. قابلیت Monitoring UI، SLD، ابزار مهندسی Desktop و Web Operator در مراحل بعدی تکمیل می‌شوند، اما قرارداد Point، identity نمادهای SLD و API تغییرات باید از ابتدا قابل توسعه باشند.

### 1.1 موارد خارج از نقش SCADA مرکزی

این سیستم نباید مسئول موارد زیر باشد، مگر اینکه در یک پروژه مستقل و با الزامات جداگانه تصویب شوند:

- اجرای حلقه‌های کنترل deterministic در سطح فرایند؛
- جایگزینی PLC، RTU یا رله حفاظتی؛
- اجرای protection و interlocking ایمنی؛
- جایگزینی کامل DCS؛
- پیاده‌سازی کامل EMS مانند state estimation، load flow، AGC یا market operation؛
- انتقال منطق ایمنی از تجهیزات میدانی به HMI یا سرور SCADA.

منطق حفاظتی و interlock بحرانی باید در تجهیزات مناسب شبکه برق باقی بماند. SCADA نقش supervisory control و مدیریت اپراتوری دارد.

---

## 2. هدف محصول

محصول باید در نهایت امکان پایش، ثبت، تحلیل و کنترل نظارتی تجهیزات شبکه برق را از یک مرکز کنترل مرکزی فراهم کند.

اهداف اصلی:

1. اتصال به RTUها، PLCها، DCSها و IEDهای موجود.
2. دریافت status، analog، counter، event و alarm.
3. نگهداری هم‌زمان مقدار، کیفیت و زمان‌های مختلف داده.
4. نمایش وضعیت جاری شبکه به اپراتور.
5. ذخیره‌سازی قابل جست‌وجوی تاریخچه.
6. نمایش تغییرات داده و رخدادهای لحظه‌ای.
7. ارائه command کنترل‌شده در مراحل بعدی.
8. اعمال دسترسی متفاوت بر اساس کاربر، سایت، سطح ولتاژ، تجهیز و نوع عملیات.
9. تحمل قطعی ارتباط، reconnect و recovery.
10. رشد تدریجی از یک شبیه‌ساز RTU تا یک شبکه صنعتی بزرگ.

---

## 3. ظرفیت هدف

این اعداد ظرفیت هدف محصول هستند، نه ظرفیت تأییدشده نسخه اول.

| شاخص | هدف فعلی |
|---|---:|
| تعداد سایت قابل پشتیبانی | 500 |
| تعداد Device هدف | 500 |
| تعداد Tag حداکثری | 300,000 |
| تعداد کاربر هم‌زمان | 50 |
| Cloud | نیاز ندارد |
| نوع استقرار | مرکزی و On-premises |
| کنترل | ابتدا read-only، سپس supervisory real-time control |
| نرخ نمونه‌برداری | گروهی و قابل تنظیم |
| پروتکل‌های اصلی | IEC 60870-5-101، IEC 60870-5-104، DNP3 |
| پروتکل‌های تکمیلی | OPC UA، IEC 61850، Modbus، MQTT، TASE.2/ICCP و موارد مورد نیاز |

### 3.1 نکته ظرفیت‌سنجی

تعداد Tag به‌تنهایی معیار ظرفیت نیست. آزمون ظرفیت باید این عوامل را هم شامل شود:

- نرخ تغییر Tagها؛
- تعداد connection و session پروتکل؛
- نرخ event و alarm؛
- نرخ write به Historian؛
- نوع نمونه‌برداری؛
- deadband؛
- تعداد queryهای تاریخی؛
- تعداد clientهای HMI؛
- اندازه backlog هنگام قطعی؛
- زمان failover و recovery؛
- مقدار retention؛
- نرخ command در فاز کنترل.

تحقیق انجام‌شده هیچ benchmark عمومی قابل انتقالی برای ترکیب دقیق 500 سایت، 500 device، 300,000 Tag و 50 کاربر هم‌زمان پیدا نکرد. این ظرفیت باید با Load Test و FAT/SAT داخلی اثبات شود.

---

## 4. فاز صفر: دریافت یک Signal و نمایش Console با IEC 60870-5-104

فاز صفر باید حداقلی، قابل آزمایش، read-only و بدون command عملیاتی باشد. در این فاز UI اختصاصی، Historian، ذخیره‌سازی Historical، SLD، Alarm و مدیریت چندکاربره در محدوده نیست.

### 4.1 هدف فاز صفر

ایجاد کوتاه‌ترین مسیر از شبیه‌ساز مستقل تا نمایش مقدار یک Signal در Console:

```text
RTU Simulator
    v
One Protocol Adapter
    v
Ingestion Service
    v
One Signal / Point
    v
Console Output
```

### 4.2 قابلیت‌های فاز صفر

- اجرای یک RTU Simulator مستقل با نقش IEC 104 Server؛
- تعریف فقط یک Signal/Point آزمایشی؛
- پیاده‌سازی فقط Adapter پروتکل IEC 60870-5-104؛
- دریافت مقدار، quality و timestamp همان Signal؛
- نمایش مقدار جاری و تغییرات آن در Console؛
- نمایش وضعیت اتصال و خطا در Console یا log؛
- تست قطع و وصل ارتباط؛
- تست مقدار نامعتبر و data quality؛
- عدم وجود UI اختصاصی، API عمومی، Historian و ذخیره‌سازی Historical.

### 4.3 انتخاب پروتکل فاز صفر

پروتکل فاز صفر به‌صورت قطعی **IEC 60870-5-104** است. Simulator می‌تواند یک اپلیکیشن مستقل باشد که نقش RTU یا IEC 104 server را اجرا می‌کند و SCADA به‌عنوان client/master به آن متصل می‌شود.

در فاز صفر فقط این موارد بررسی می‌شوند:

- برقراری و حفظ اتصال TCP؛
- دریافت داده‌های analog و digital؛
- دریافت کیفیت و timestamp؛
- پشتیبانی از cyclic و spontaneous data در محدوده Simulator؛
- تشخیص تغییر و انتشار آن به HMI؛
- reconnect و نمایش وضعیت ارتباط.

OPC UA، DNP3، IEC 60870-5-101 و سایر پروتکل‌ها به فازهای بعدی منتقل می‌شوند.

برای پروژه واقعی برق، پیشنهاد roadmap این است:

```text
Simulator داخلی ساده
    v
OPC UA برای تست مدل و ingestion
    v
IEC 60870-5-104 برای تست TCP telecontrol
    v
DNP3 برای تست utility communication
    v
IEC 60870-5-101 برای ارتباط serial
    v
IEC 61850 / Modbus / MQTT بر اساس نیاز سایت‌ها
```

Simulator داخلی باید از ابتدا طوری طراحی شود که adapter پروتکل را بتوان بدون تغییر در مدل داخلی جایگزین کرد.

---

## 5. مدل داده پایه

مدل داخلی نباید مستقیماً به ساختار یک پروتکل وابسته باشد.

### 5.1 سلسله‌مراتب پیشنهادی

```text
Organization
  └── Region
        └── Site
              └── Substation
                    └── VoltageLevel
                          └── Bay / Feeder
                                └── Device / RTU / IED
                                      └── Point / Tag
```

### 5.2 نمونه داده Point Sample

```json
{
  "site_id": "SITE-001",
  "device_id": "RTU-001",
  "point_id": "FEEDER-01.BREAKER.STATUS",
  "protocol": "iec104",
  "protocol_address": {
    "common_address": 1,
    "information_object_address": 1001,
    "type_id": 30
  },
  "value": true,
  "engineering_value": true,
  "quality": "good",
  "source_timestamp": "2026-12-25T10:00:00.125Z",
  "receive_timestamp": "2026-12-25T10:00:00.180Z",
  "persist_timestamp": "2026-12-25T10:00:00.210Z",
  "sequence": 10231,
  "communication_state": "connected",
  "reason_for_change": "spontaneous"
}
```

### 5.3 Objectهای قابل تعریف توسط Admin

در مراحل مهندسی، Admin باید بتواند Objectهای دامنه برق را بدون تغییر کد اصلی ایجاد و پیکربندی کند. Objectهای اولیه می‌توانند شامل موارد زیر باشند:

- Line / Feeder؛
- Busbar؛
- Breaker؛
- Disconnector / Isolator؛
- Transformer؛
- Current Transformer و Voltage Transformer؛
- Meter؛
- RTU / IED؛
- Point / Signal.

هر Object باید شناسه پایدار، نوع، نام نمایشی، parent/child، روابط توپولوژیک، Pointهای مرتبط، وضعیت quality و configuration version داشته باشد. تعریف Object با ایجاد آزادانه فیلدهای بدون قرارداد متفاوت است؛ type، schema، validation، lifecycle و audit باید کنترل‌شده باشند.

### 5.4 استنتاج وضعیت برق‌داری خط

در مراحل بعدی، وضعیت **برق‌دار / بی‌برق / نامشخص** خط یا Feeder باید به‌صورت خودکار از وضعیت تجهیزات کلیدی و داده‌های اندازه‌گیری استنتاج شود؛ این مقدار نباید صرفاً یک Tag دستی باشد.

منطق اولیه برای یک خط:

1. شناسایی Breaker و Disconnectorهای دو سر خط از مدل توپولوژی؛
2. خواندن وضعیت واقعی هر دو طرف و quality آن‌ها؛
3. اعمال قواعد اتصال و مسیر تغذیه؛
4. استفاده از ولتاژ یا جریان اندازه‌گیری‌شده برای تأیید در صورت وجود؛
5. تولید نتیجه `energized`، `de-energized` یا `unknown` همراه با دلیل، زمان و quality؛
6. نمایش نتیجه در SLD و ثبت تغییر به‌عنوان Event در مراحل دارای UI/Event Store.

اگر یکی از وضعیت‌های کلیدی bad، stale یا communication-lost باشد، نتیجه نباید به‌صورت قطعی برق‌دار یا بی‌برق اعلام شود، مگر اینکه Rule Engine بر اساس شواهد معتبر دیگر نتیجه را تأیید کند. این منطق باید قابل پیکربندی، قابل تست با topologyهای مختلف و جدا از protection/interlocking ایمنی باشد.

### 5.5 الزامات کیفیت داده

Quality باید از value جدا باشد و حداقل حالات زیر را پشتیبانی کند:

- good؛
- bad؛
- uncertain؛
- stale؛
- substituted؛
- communication-lost؛
- out-of-range؛
- timestamp-invalid؛
- duplicate؛
- out-of-order.

---

## 6. نمونه‌برداری گروهی

نرخ نمونه‌برداری برای هر Tag نباید به‌صورت مستقل و بدون کنترل تعریف شود. Tagها باید در Tag Group یا Scan Group قرار بگیرند.

نمونه گروه‌ها:

```text
fast-analog-100ms
fast-status-1s
normal-analog-5s
slow-analog-30s
counters-60s
on-change-events
historian-deadband
```

هر گروه حداقل باید این تنظیمات را داشته باشد:

- scan interval؛
- timeout؛
- retry count؛
- deadband؛
- priority؛
- max batch size؛
- enable/disable؛
- backoff؛
- historian policy؛
- alarm policy.

در مراحل بعدی، event-driven و spontaneous data باید مستقل از polling پشتیبانی شود.

---

## 7. معماری سرویس‌ها

برای فاز صفر می‌توان deployment را ساده نگه داشت، اما مرزهای منطقی باید از ابتدا مشخص باشند.

### 7.1 اجزای پیشنهادی

| جزء | مسئولیت |
|---|---|
| RTU Simulator | تولید داده، خطا، timestamp و سناریو |
| Protocol Adapter | ارتباط با یک پروتکل و تبدیل packet به نمونه داخلی |
| Connection Manager | lifecycle، reconnect، timeout و health |
| Ingestion Service | دریافت، اعتبارسنجی و نرمال‌سازی |
| Real-Time State Store | آخرین وضعیت قابل دسترس هر Point |
| Historian Writer | ثبت تاریخچه و مدیریت backpressure |
| Alarm/Event Engine | تشخیص، ذخیره و lifecycle رخدادها |
| API Service | ارائه مقدار جاری و تاریخچه |
| HMI | نمایش وضعیت، trend و alarm |
| Configuration Service | سایت، device، point و groupها |
| Audit Service | ثبت تغییرات و عملیات کاربران |
| Observability | log، metric، trace و health |
| Engineering/Admin Desktop | طراحی SLD، تعریف سیگنال، پیکربندی و commissioning در مراحل بعدی |
| Web Operator Client | نمایش زنده، SLD عملیاتی، تغییرات، alarm/event و کنترل آتی |
| Inter-Control-Center Adapter | ارتباط آتی بین مراکز با TASE.2/ICCP، مستقل از IEC 104 field adapter |

### 7.2 اصل جداسازی

یک process واحد نباید هم‌زمان مسئول این موارد باشد:

- تمام connectionهای RTU؛
- queryهای سنگین Historian؛
- سرویس‌دهی 50 کاربر؛
- alarm processing؛
- ارسال command.

در فاز صفر ممکن است چند جزء در یک deployment اجرا شوند، اما interface و failure domain آن‌ها باید جدا طراحی شود.

### 7.3 مرز Engineering و Operator

Engineering/Admin Desktop نباید محل اجرای دائمی عملیات اپراتوری باشد و Web Operator نباید امکان تغییر آزادانه configuration یا SLD را داشته باشد. انتشار configuration باید versioned، قابل اعتبارسنجی، قابل audit و در صورت نیاز نیازمند approval باشد. SLD عملیاتی از configuration مهندسی تولید می‌شود، اما runtime باید بتواند نسخه منتشرشده را مستقل و قابل ردیابی مصرف کند.

### 7.4 ارتباط بین مراکز کنترل با TASE.2/ICCP

TASE.2/ICCP برای تبادل داده بین control centerها، EMS/DMS/SCADA و سایر سامانه‌های utility در roadmap نهایی قرار می‌گیرد. این Adapter باید مستقل از IEC 60870-5-104 field acquisition باشد و حداقل موارد زیر را پوشش دهد:

- bilateral table و object/data-set mapping؛
- نقش client/server و جهت تبادل؛
- measured value، status، quality و timestamp؛
- data exchange لحظه‌ای و در صورت نیاز historical/scheduling؛
- کنترل مجوزها و audit برای operator command؛
- TLS، گواهی و مدیریت چرخه کلید؛
- timeout، reconnect، failover، rate limit و health؛
- conformance و interoperability test با مرکز مقابل.

منبع تحقیق و پیوندهای مستند در `docs/research/gui-and-intercenter-protocols.md` ثبت شده است.

---

## 8. ارتباطات و Protocol Adapter

هر adapter باید یک قرارداد مشترک داخلی ارائه کند و جزئیات پروتکل را پنهان نگه دارد.

### 8.1 قرارداد حداقلی Adapter

```text
connect()
disconnect()
read(group)
subscribe(points)
write(command)             // در فازهای بعدی
health()
get_quality()
get_source_timestamp()
acknowledge_transport()
```

### 8.2 الزامات همه Adapterها

- timeout اجباری؛
- retry محدود؛
- exponential backoff؛
- circuit breaker یا حالت مشابه؛
- reconnect مستقل برای هر Device؛
- health state؛
- quality mapping؛
- source timestamp؛
- duplicate detection؛
- out-of-order handling؛
- metrics؛
- log قابل جست‌وجو؛
- graceful shutdown.

نام پروتکل در brochure برای تأیید interoperability کافی نیست. برای IEC 101/104 و DNP3 باید profile، نقش Master/Slave، spontaneous/unsolicited، timestamp، quality، command و reconnect با Simulator و RTU واقعی تست شود.

---

## 9. Historian و ذخیره‌سازی

Historian باید از Real-Time State و مسیر HMI جدا باشد.

### 9.1 حداقل اطلاعات ذخیره‌شده

- point identity؛
- raw value؛
- engineering value؛
- quality؛
- source timestamp؛
- receive timestamp؛
- persist timestamp؛
- sequence؛
- protocol address؛
- source device؛
- reason for change؛
- communication state.

### 9.2 الزامات ذخیره‌سازی

- batch write؛
- bounded queue؛
- backpressure؛
- retry؛
- store-and-forward؛
- quarantine برای رکوردهای ناموفق؛
- deduplication policy؛
- out-of-order policy؛
- retention policy؛
- partitioning؛
- backup و restore؛
- query مستقل از write path.

در فاز صفر Historian وجود ندارد، اما قرارداد داده نباید بعداً مانع افزودن retention، compression، replay و archive شود.

---

## 10. Alarm، Event و Audit

این سه نوع داده باید از هم جدا بمانند.

| نوع | کاربرد |
|---|---|
| Alarm | وضعیت نیازمند توجه اپراتور |
| Event | ثبت رخداد فرایندی و زمانی |
| Audit | ثبت مسئولیت‌پذیری کاربر و تغییر سیستم |

Alarm lifecycle پیشنهادی:

```text
Normal → Active → Acknowledged → Cleared
                  └── Shelved / Suppressed
```

Audit برای عملیات حساس باید شامل موارد زیر باشد:

- actor؛
- role؛
- client؛
- site؛
- device؛
- point؛
- operation؛
- old value؛
- new value؛
- reason؛
- source timestamp؛
- server timestamp؛
- result؛
- correlation ID.

وجود Alarm Journal به‌تنهایی Audit Trail کامل محسوب نمی‌شود.

---

## 11. کنترل و Command در مراحل بعدی

فاز صفر read-only است. اما مدل داخلی باید برای command آینده آماده باشد.

Command باید یک state machine باشد:

```text
Requested
  → Authorized
  → Selected
  → Sent
  → Acknowledged
  → Executed
  → Failed / TimedOut / Expired
```

الزامات آتی:

- authorization بر اساس سایت، سطح ولتاژ، تجهیز و نوع command؛
- select-before-operate در صورت نیاز پروتکل؛
- interlock و permissive؛
- reservation؛
- timeout؛
- retry محدود و قابل مشاهده؛
- idempotency؛
- correlation ID؛
- feedback verification؛
- audit کامل؛
- جلوگیری از duplicate command؛
- جلوگیری از ارسال هم‌زمان فرمان متعارض.

SCADA نباید محل protection یا interlock ایمنی باشد. این کنترل‌ها باید در RTU، PLC، IED یا سیستم حفاظتی مناسب باقی بمانند.

---

## 12. امنیت و سطح دسترسی

سطح امنیت پروژه هنوز به‌صورت رسمی تعیین نشده است. این موضوع باید در یک Security Requirements Document جداگانه تثبیت شود.

حداقل نقش‌ها:

- Viewer؛
- Alarm Acknowledger؛
- Operator؛
- Supervisor؛
- Engineer؛
- Historian/Reporting User؛
- Security Administrator؛
- System Administrator.

محدوده دسترسی باید بتواند بر اساس این ابعاد محدود شود:

```text
Role
+ Region
+ Site
+ Substation
+ Voltage Level
+ Device
+ Point
+ Operation Type
```

برای deployment بدون Cloud باید این موارد بررسی شوند:

- شبکه‌بندی و Zoneها؛
- TLS؛
- گواهی و lifecycle کلیدها؛
- authentication محلی یا سازمانی؛
- MFA در صورت امکان؛
- least privilege؛
- account/session management؛
- audit و retention؛
- backup/restore؛
- patch و upgrade؛
- جداسازی operator و engineer؛
- کنترل عملیات Write.

وجود DNP3 Secure Authentication یا TLS به‌تنهایی جایگزین RBAC و audit داخلی نیست.

---

## 13. نقشه راه توسعه

### مرحله آماده‌سازی: تثبیت نیازمندی و قراردادها

خروجی‌ها:

- `docs/project-scope.md`؛
- domain model؛
- Point Sample contract؛
- quality model؛
- protocol adapter contract؛
- simulator scenario format؛
- test strategy؛
- security assumptions؛
- decision log.

معیار عبور:

- مدل داده و مرز SCADA/DCS تأیید شده باشد؛
- فاز صفر read-only مشخص باشد؛
- پروتکل اول انتخاب شده باشد.

### مرحله 0: Minimal Vertical Slice کنسولی با IEC 104

قابلیت‌ها:

- یک Simulator مستقل با نقش IEC 104 server؛
- یک IEC 60870-5-104 Adapter در SCADA؛
- فقط یک Signal/Point؛
- آخرین مقدار، quality و timestamp؛
- نمایش لحظه‌ای مقدار و تغییر آن در Console؛
- وضعیت اتصال و خطا در Console یا log؛
- تست قطع و وصل ارتباط؛
- بدون UI اختصاصی، API عمومی، Historian و ذخیره‌سازی Historical.

معیار عبور:

- داده از Simulator تا Console بدون دخالت دستی عبور کند؛
- تغییر مقدار در Console قابل مشاهده باشد؛
- قطع و وصل ارتباط تست شده باشد؛
- داده نامعتبر به‌درستی علامت‌گذاری شود؛
- تست‌ها deterministic باشند؛
- هیچ Historical record در فاز صفر وجود نداشته باشد.

### مرحله 1: کیفیت acquisition

قابلیت‌ها:

- Tag Group؛
- timeout و retry؛
- reconnect؛
- event و spontaneous data؛
- duplicate و out-of-order handling؛
- source/receive/persist timestamp؛
- bounded queue؛
- store-and-forward؛
- Simulator failure injection.

### مرحله 2: Protocol Foundation

ترتیب پیشنهادی پس از تثبیت فاز صفر:

1. DNP3؛
2. IEC 60870-5-101؛
3. IEC 61850 و Modbus بر اساس نیاز؛
4. MQTT برای integration و edge transport؛
5. TASE.2/ICCP برای ارتباط بین مراکز کنترل و سامانه‌های utility.

هر Adapter باید با یک conformance checklist جدا پذیرفته شود.

### مرحله 3: مدل مهندسی و چندسایتی

قابلیت‌ها:

- Site/Region/Substation/Voltage Level؛
- Device و RTU registry؛
- Point template؛
- versioned configuration؛
- import/export؛
- bulk provisioning؛
- migration؛
- configuration validation؛
- 500-site test dataset.
- Engineering/Admin Desktop برای مدیریت configuration؛
- کتابخانه نمادها و مدل SLD؛
- versioned SLD و Point-to-symbol mapping؛
- Objectهای قابل تعریف توسط Admin با schema و validation؛
- تعریف روابط topology بین Objectها؛
- Ruleهای قابل پیکربندی برای استنتاج وضعیت خط؛

### مرحله 4: Alarm، Event و HMI عملیاتی

قابلیت‌ها:

- alarm state machine؛
- priority؛
- acknowledge؛
- shelving/suppression؛
- alarm flood handling؛
- event journal؛
- audit trail؛
- trend؛
- one-line و topology view؛
- Web Operator Client؛
- فیلتر و نمایش لحظه‌ای تغییرات نقاط؛
- نمایش وضعیت energized/de-energized/unknown خطوط در SLD؛
- operator workflow.

### مرحله 5: کنترل نظارتی

قابلیت‌ها:

- command state machine؛
- authorization؛
- select-before-operate؛
- interlock/permissive integration؛
- timeout و feedback؛
- reservation؛
- command audit؛
- duplicate protection؛
- simulator command response.

این مرحله بدون تأیید متخصص بهره‌برداری و ایمنی شبکه برق وارد محیط واقعی نشود.

### مرحله 5.1: ارتباط بین مراکز کنترل

این مرحله پس از تثبیت acquisition و HMI عملیاتی اجرا می‌شود و شامل یک Adapter مستقل برای TASE.2/ICCP است:

- تعریف bilateral table و mapping بین مراکز؛
- تبادل status، measurement، quality و timestamp؛
- مدیریت client/server و direction؛
- TLS و certificate lifecycle؛
- reconnect، failover و health؛
- کنترل مجوز و audit برای داده یا command قابل تبادل؛
- conformance و interoperability test با مرکز مقابل.

### مرحله 6: مقیاس و High Availability

قابلیت‌ها:

- partitioning سایت‌ها؛
- worker/connection groups؛
- active/passive server؛
- redundant communication؛
- historian redundancy؛
- backup/restore؛
- disaster recovery؛
- load balancer برای clientها در صورت نیاز؛
- upgrade و rollback.

### مرحله 7: اعتبارسنجی هدف نهایی

آزمون‌ها:

- 500 سایت؛
- 500 device؛
- 300,000 tag؛
- 50 کاربر هم‌زمان؛
- چند نرخ تغییر؛
- alarm burst؛
- historical query concurrency؛
- WAN outage؛
- backlog replay؛
- server failure؛
- database failure؛
- split-brain؛
- restart؛
- backup restore؛
- security negative tests.
- TASE.2/ICCP interoperability و failure tests در صورت فعال شدن این مرحله.

---

## 14. معیارهای پذیرش فاز صفر

فاز صفر زمانی پذیرفته می‌شود که:

- Simulator بتواند یک Signal/Point را تولید کند؛
- داده همان Signal از Adapter به مسیر دریافت برسد؛
- value، quality و timestamp حفظ شوند؛
- مقدار جاری در Console نمایش داده شود؛
- تغییر مقدار در Console قابل مشاهده باشد؛
- قطع ارتباط تشخیص داده شود؛
- reconnect انجام شود؛
- داده خراب به‌عنوان bad یا uncertain ثبت شود؛
- داده تکراری طبق policy مدیریت شود؛
- source timestamp با receive timestamp اشتباه نشود؛
- restart سرویس رفتار تعریف‌شده داشته باشد؛
- تست‌های unit و integration تکرارپذیر باشند؛
- وضعیت اتصال و خطا در Console یا log قابل مشاهده باشد؛
- هیچ UI اختصاصی، API عمومی، Database یا Historian لازم نباشد؛
- هیچ command واقعی به RTU یا تجهیز صنعتی ارسال نشود.

---

## 15. مواردی که باید بعداً تصمیم‌گیری شوند

1. نرخ‌های واقعی نمونه‌برداری و نرخ تغییر برای انواع Point.
2. مدت نگهداری داده خام و داده فشرده.
3. مقدار RTO و RPO.
4. حداکثر زمان مجاز نمایش داده قدیمی.
5. نوع database و Historian برای فازهای بعدی.
6. سیستم‌عامل هدف.
7. جزئیات نسخه .NET، استانداردهای کدنویسی و ابزارهای CI.
8. topology شبکه کنترل و DMZ.
9. روش authentication و اتصال به Directory.
10. سطح انطباق امنیتی مورد نیاز.
11. نیاز به redundancy در مرکز کنترل و سایت‌ها.
12. protocol profile دقیق IEC 101/104 و DNP3.
13. نوع دقیق DCS/PLC/RTUهای موجود.
14. سیاست time synchronization.
15. نیاز به IEC 61850 و CIM.
16. مدل مجوزدهی per-site، per-voltage-level و per-command.
17. جزئیات UX، فناوری و بسته‌بندی Engineering/Admin Desktop و Web Operator Client.
18. روش deployment، backup و upgrade.
19. نیاز به edge buffering در سایت‌ها.
20. الزامات FAT، SAT، commissioning و change management.

---

## 16. نتیجه تحقیق محصولات مرجع

تحقیق شش خانواده محصول نشان داد که الگوهای زیر بین محصولات بزرگ SCADA برق و utility تکرار می‌شوند:

- جداسازی acquisition، real-time state، historian و presentation؛
- مدل‌سازی سلسله‌مراتبی Site/Device/Point؛
- حفظ source timestamp، receive timestamp و quality؛
- buffering و store-and-forward؛
- افزونگی در چند fault domain؛
- command به‌صورت workflow، نه write ساده Tag؛
- تفکیک alarm، event و audit؛
- RBAC و کنترل دسترسی دامنه‌ای؛
- sizing بر اساس workload، نه تعداد Tag؛
- simulator و failure injection برای FAT.
- جداسازی Engineering/Admin Desktop از Web Operator Client؛
- قرار دادن TASE.2/ICCP در یک adapter مستقل برای ارتباط بین مراکز.

گزارش مقایسه‌ای در این فایل قرار دارد:

```text
docs/research/comparison-matrix.md
```

گزارش‌های تفصیلی محصولات نیز در این مسیر هستند:

```text
docs/research/vendors/
```

یافته‌های تکمیلی درباره GUI مهندسی/اپراتوری و TASE.2/ICCP در این فایل ثبت شده است:

```text
docs/research/gui-and-intercenter-protocols.md
```

محصولات بررسی‌شده عبارت‌اند از:

- Siemens WinCC OA؛
- AVEVA System Platform / InTouch؛
- Inductive Automation Ignition؛
- ABB Network Manager / MicroSCADA X / COM600F؛
- OSI/Emerson utility offerings؛
- Schneider EcoStruxure Geo SCADA Expert و GE Vernova utility SCADA.

این محصولات برای استخراج الگوهای معماری بررسی شده‌اند. انتخاب یک محصول تجاری یا کپی مستقیم معماری آن‌ها هدف پروژه نیست.

---

## 17. اصل حاکم بر توسعه با AI Agent

AI Agent باید در هر مرحله یک تغییر کوچک، مستند و قابل آزمایش ایجاد کند.

برای هر قابلیت:

```text
Requirement
  → Contract
  → Test cases
  → Implementation
  → Failure test
  → Review
  → CI
```

هیچ Agentی نباید بدون قرارداد، تست و معیار پذیرش مشخص، یک زیرسیستم بزرگ SCADA را یک‌باره تولید کند.
