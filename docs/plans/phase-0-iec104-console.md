# طرح اجرایی فاز صفر: IEC 60870-5-104 Console

## وضعیت

- وضعیت: آماده پیاده‌سازی در OpenCode
- فناوری: C# و .NET
- هدف: دریافت یک Signal از RTU Simulator مستقل و نمایش مقدار آن در Console
- UI اختصاصی: خارج از محدوده
- Database/Historian: خارج از محدوده
- Command: ممنوع

## دامنه دقیق

فاز صفر شامل دو Process مستقل است:

```text
RTU Simulator (IEC 104 Server)
          ↓ TCP / IEC 60870-5-104
SCADA Console Client (IEC 104 Client/Master)
          ↓
Console Output
```

Simulator باید بتواند یک Signal دیجیتال یا آنالوگ را تولید کند و مقدار آن را طبق سناریوی deterministic تغییر دهد. Client باید به Simulator متصل شود، مقدار را دریافت کند و مقدار اولیه و هر تغییر بعدی را در Console نمایش دهد.

## اجزای فاز صفر

### 1. `RtuSimulator`

مسئولیت‌ها:

- اجرای IEC 104 Server روی localhost؛
- ارائه یک Point آزمایشی؛
- تولید مقدار اولیه؛
- تغییر مقدار بر اساس سناریوی deterministic؛
- ارسال کیفیت و Timestamp؛
- امکان قطع ارتباط برای تست؛
- عدم اجرای هیچ Command واقعی.

### 2. `Iec104ConsoleClient`

مسئولیت‌ها:

- اتصال به Simulator؛
- timeout و shutdown قابل کنترل؛
- دریافت مقدار Point؛
- تبدیل داده پروتکل به مدل داخلی؛
- نمایش مقدار، کیفیت، Source Timestamp و Receive Timestamp؛
- نمایش تغییرات؛
- تشخیص قطع ارتباط و تلاش محدود برای reconnect؛
- عدم ذخیره‌سازی داده.

### 3. قرارداد داخلی Signal

```text
SignalId
Value
ValueType
Quality
SourceTimestamp
ReceiveTimestamp
CommunicationState
ChangeReason
```

این قرارداد باید مستقل از نام کلاس‌ها و API کتابخانه IEC 104 باشد.

## تصمیم‌های فنی که قبل از کدنویسی باید ثبت شوند

1. نسخه SDK و Target Framework مورد استفاده؛
2. کتابخانه IEC 104 و وضعیت مجوز آن؛
3. نقش دقیق Simulator و Client؛
4. Type ID و Common Address و Information Object Address؛
5. نوع Signal اولیه؛
6. نحوه تولید Timestamp؛
7. رفتار reconnect و سقف retry؛
8. قالب خروجی Console؛
9. روش اجرای دو Process در تست Integration؛
10. روش جلوگیری از ارسال Command.

Agent معماری باید این تصمیم‌ها را در یک ADR یا همین طرح تکمیل کند. انتخاب کتابخانه بدون بررسی API، License، تست‌پذیری و Interoperability مجاز نیست.

## معیارهای پذیرش

فاز صفر فقط زمانی پذیرفته می‌شود که:

1. Simulator مستقل اجرا شود؛
2. Client به آن با IEC 104 متصل شود؛
3. حداقل یک Signal دریافت شود؛
4. مقدار اولیه در Console نمایش داده شود؛
5. تغییر مقدار بدون Restart در Console دیده شود؛
6. Quality و Source/Receive Timestamp نمایش داده شوند؛
7. قطع ارتباط تشخیص داده شود؛
8. Reconnect محدود و قابل مشاهده انجام شود؛
9. خطای malformed یا quality نامعتبر باعث Crash کل Client نشود؛
10. هیچ Command یا Write به Simulator ارسال نشود؛
11. هیچ Database، Historian یا فایل Historical ایجاد نشود؛
12. Unit و Integration Test قابل تکرار باشند.

## سناریوهای تست

- اتصال موفق؛
- مقدار اولیه دیجیتال؛
- تغییر دیجیتال؛
- مقدار اولیه آنالوگ؛
- تغییر آنالوگ؛
- quality خوب؛
- quality نامعتبر؛
- timestamp منبع؛
- قطع قبل از اتصال؛
- قطع بعد از دریافت مقدار؛
- reconnect موفق؛
- reconnect ناموفق و پایان retry؛
- shutdown تمیز؛
- توقف Simulator؛
- عدم ارسال Command.

## محدوده خارج از فاز صفر

- SLD و GUI؛
- ASP.NET Core API؛
- WebSocket عمومی؛
- Authentication و RBAC؛
- Alarm/Event Engine؛
- Historian و Database؛
- چند Device و چند Site؛
- DNP3، IEC 101، OPC UA و TASE.2؛
- Object Designer؛
- محاسبه energized/de-energized؛
- ارسال Command.

## ترتیب اجرای Agentها در OpenCode

1. `explorer`: بررسی repository و ابزارهای نصب‌شده؛
2. `architect`: تکمیل طرح و ADR کتابخانه IEC 104؛
3. `tester`: نوشتن تست‌ها و fixtureهای Simulator؛
4. `build`: ایجاد Solution و پیاده‌سازی حداقلی؛
5. `reviewer`: بررسی قرارداد، خطاها و scope creep؛
6. `security-reviewer`: بررسی ارتباط شبکه‌ای، timeout، reconnect و جلوگیری از Write.

هیچ Agentی مجاز نیست قبل از تصویب قرارداد و تست‌ها قابلیت خارج از این سند اضافه کند.
