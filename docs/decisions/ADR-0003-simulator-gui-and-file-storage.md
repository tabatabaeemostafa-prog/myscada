# ADR-0003: انتخاب GUI و ذخیره‌سازی فایل برای RTU Simulator فاز صفر

- وضعیت: پذیرفته‌شده و پیاده‌سازی‌شده
- تاریخ: ۲۰۲۶-۱۲-۳۰
- مرتبط: `ADR-0001`، `ADR-0002`، `docs/plans/phase-0-simulator-gui.md`، `docs/plans/phase-0-architecture.md`

## زمینه

RTU Simulator فاز صفر تا این تغییر یک Console App تک‌Signal با دو نقطه ثابت Digital/Analog بود. نیاز جدید:

- GUI ساده فقط برای RTU Simulator (نه HMI اپراتوری، نه Engineering Desktop، نه SLD)؛
- بارگذاری Signalها از Configuration با تعداد متغیر (حداقل 100 Signal در تست) و رنج‌های آدرس‌دهی Digital/Analog جدا و قابل تنظیم؛
- تغییر مقدار و Quality از GUI و ارسال Spontaneous در صورت پشتیبانی واقعی کتابخانه؛
- ذخیره آخرین State در فایل JSON بدون Database و بدون Historical؛
- حفظ Console Client به‌عنوان Client/Master فقط‌خواندنی.

## تصمیم ۱: قابلیت‌های واقعی lib60870.NET 2.3.0 (بررسی‌شده)

بررسی سورس کتابخانه (نسخه 2.3.0) و Probeهای قبلی نشان داد:

| قابلیت | وضعیت واقعی | نتیجه طراحی |
|---|---|---|
| ارسال Spontaneous | `IMasterConnection.SendASDU(asdu)` با COT=`SPONTANEOUS` پشتیبانی می‌شود | برای هر تغییر Signal فعال، یک ASDU تک‌Object با COT=Spontaneous ارسال می‌شود |
| General Interrogation | `InterrogationHandler` با `SendACT_CON`/`SendASDU`/`SendACT_TERM` | همه Signalهای فعالِ همان CA در چند ASDU گروه‌بندی‌شده بر اساس `(CA, TypeId)` و Chunk‌شده بر اساس فضای ASDU پاسخ داده می‌شوند |
| ASDU چند-Object | `ASDU.AddInformationObject` تا پر شدن فضای ASDU (پیش‌فرض 249 بایت) و حداکثر 127 Object را می‌پذیرد؛ همه Objectها باید یک TypeID و یک CA داشته باشند | Chunking با تلاش برای افزودن Object و شروع ASDU جدید وقتی کتابخانه `false` برگرداند |
| TypeIDهای 30 (`M_SP_TB_1`) و 36 (`M_ME_TF_1`) | پشتیبانی کامل همراه Quality و CP56Time2a | Digital=30، Analog=36؛ ترکیب دیگر در Configuration رد می‌شود |
| زمان | CP56Time2a با دقت میلی‌ثانیه؛ قرارداد UTC پروژه | Source Timestamp به UTC میلی‌ثانیه Truncate و Encode می‌شود |
| Quality | `QualityDescriptor` با Flagهای IV/NT/SB/BL/OV | نگاشت Presetها در بخش «نگاشت Quality» |
| اتصال فعال | رویداد `ACTIVE` برای اولین STARTDT صادر نمی‌شود؛ اتصال در `InterrogationHandler` قابل ثبت است | اتصال فعال در GI ثبت می‌شود؛ Spontaneous فقط وقتی اتصال فعال ثبت‌شده وجود دارد ارسال می‌شود (تا GI اول، مقدار در State Store می‌ماند) |
| چند Client هم‌زمان | `Server` پشتیبانی می‌کند اما فاز صفر `MaxOpenConnections=1` دارد | فقط یک Client؛ تعداد Client متصل از `Server.OpenConnections` خوانده می‌شود |
| پاسخ خودکار کتابخانه | برای بعضی COTهای غیرمنتظره روی Typeهای 100..103/105 و `C_TS_TA_1=107` کتابخانه خودش پاسخ می‌دهد | این محدودیت در ADR-0002 و طرح فاز صفر ثبت شده؛ هیچ Command Handler ثبت نمی‌شود و هیچ مسیر تغییر وضعیت از شبکه وجود ندارد |
| TLS/Authentication | ندارد | فقط Loopback یا شبکه آزمایشی ایزوله؛ Bind پیش‌فرض `127.0.0.1` |

نتیجه: Spontaneous، GI، TypeIDها، Timestamp و Quality همه واقعاً توسط کتابخانه پشتیبانی می‌شوند و نیازی به پیاده‌سازی موازی IEC 104 نیست.

## تصمیم ۲: Framework رابط کاربری — Avalonia UI 11.3.24

گزینه‌های بررسی‌شده:

| گزینه | ارزیابی | نتیجه |
|---|---|---|
| **Avalonia UI 11.3.24** | Cross-platform (Windows/Linux)، سازگار با .NET 10 (Target بسته net8.0)، XAML، MVVM بدون Dependency اضافی، بسته رسمی `Avalonia.Headless.XUnit` برای Smoke Test بدون Display | **انتخاب‌شده** |
| WPF | فقط Windows؛ نیازمند WindowsDesktop TFM و عدم امکان تست Headless تمیز | رد |
| .NET MAUI | سنگین، نیازمند Workloadهای بزرگ، مناسب Desktop ساده فاز صفر نیست | رد |
| WinForms | فقط Windows، Design زمان‌اجرا ضعیف، تست خودکار دشوار | رد |
| Web UI (Blazor/ASP.NET) | خارج از هدف «GUI ساده Desktop برای Simulator» و نیازمند Host/Browser | رد |

بسته‌های اضافه‌شده (همه فقط در پروژه GUI و پروژه تست GUI):

- `Avalonia` 11.3.24 — هسته UI.
- `Avalonia.Desktop` 11.3.24 — Backendهای Desktop (Win32/X11/macOS) برای `UsePlatformDetect`.
- `Avalonia.Themes.Fluent` 11.3.24 — تم پایه.
- `Avalonia.Fonts.Inter` 11.3.24 — فونت پیش‌فرض قابل حمل.
- `Avalonia.Headless.XUnit` 11.3.24 (فقط تست) — اجرای Smoke Test پنجره بدون Display. وابستگی Transitive آن `xunit.core 2.4.0` است که با `xunit 2.9.3` موجود سازگار است.

GUI فقط Window ساده Simulator است (Status، فهرست Signalها با جست‌وجو/فیلتر، ویرایش مقدار/Quality، Apply/Save/Reset/Reload، Log تغییرات). GUI هیچ Socket یا Packet IEC 104 تولید نمی‌کند و فقط با `SimulatorApplicationService` کار می‌کند. ViewModelها فقط از BCL استفاده می‌کنند تا بدون Avalonia نیز قابل تست باشند؛ فقط Smoke Test پنجره به Avalonia.Headless نیاز دارد.

## تصمیم ۳: ذخیره‌سازی فایل JSON بدون Database

- **کتابخانه:** `System.Text.Json` (داخل BCL، بدون Package جدید). نوشتن و خواندن دستی با خطاهای دارای Context (`signals[i]`, SignalId، CA، IOA، TypeId).
- **فایل‌ها:** Configuration در `config/simulator.config.json` و Runtime State در `state/simulator.state.json` (مسیر هر دو با `--config` و `--state` قابل تغییر؛ پیش‌فرض نسبت به Current Working Directory است، نه مسیر نصب).
- **جداسازی:** ذخیره State هرگز فایل Configuration را تغییر نمی‌دهد. State فقط آخرین وضعیت است و هیچ History/Trend ذخیره نمی‌شود (فقط آرایه `signals` با یک رکورد برای هر Signal).
- **AtomicJsonFileStore:**
  1. نوشتن JSON کامل در فایل موقت هم‌پوشه (`<file>.tmp-<guid>`)؛
  2. `Flush(flushToDisk: true)`؛
  3. اگر فایل مقصد وجود دارد `File.Replace(temp, target, target + ".bak")` (جایگزینی Atomic + Backup از آخرین نسخه سالم)؛ در غیر این صورت `File.Move(temp, target)`؛
  4. در خطا، فایل موقت حذف و `StorageException` پرتاب می‌شود؛ فایل اصلی دست‌نخورده می‌ماند؛
  5. نوشتن‌های هم‌زمان با `SemaphoreSlim` در هر Store سریال می‌شوند؛
  6. خواندن: ابتدا فایل اصلی اعتبارسنجی می‌شود؛ اگر نبود یا خراب بود، `*.bak` اعتبارسنجی و در صورت سالم بودن استفاده می‌شود؛ اگر هیچ‌کدام سالم نبود، State با مقادیر Initial آغاز می‌شود و هشدار/خطا به GUI اعلام می‌شود (بدون Crash). فایل‌های `*.tmp-*` نادیده گرفته می‌شوند.
- **Schema Version و Migration:** هر دو فایل `schemaVersion` دارند. نسخه جاری `1` است. نسخه بزرگ‌تر از پشتیبانی‌شده با خطای واضح رد می‌شود؛ نقطه توسعه `SimulatorJsonMigrations` برای نسخه‌های آینده در نظر گرفته شده است.
- **Auto-save:** پس از هر تغییر موفق، ذخیره با Debounce (پیش‌فرض ۵۰۰ میلی‌ثانیه) زمان‌بندی می‌شود؛ تغییرات پیاپی فقط یک نوشتن ایجاد می‌کنند. دکمه Save ذخیره فوری است. هنگام Shutdown، ذخیره معلق Flush می‌شود. خطای Permission/Disk Full/IO ثبت و به GUI اعلام می‌شود و برنامه را نمی‌بندد.
- **Reset:** مقدار Signal انتخاب‌شده به آخرین State ذخیره‌شده روی دیسک (اگر برای همان Signal معتبر بود) وگرنه به Initial Value/Quality تعریف‌شده برمی‌گردد و به‌عنوان یک Change Event اعمال می‌شود.
- **Reload:** خواندن دوباره Configuration و State از دیسک پس از Validation؛ در صورت خطا Runtime فعلی دست‌نخورده می‌ماند و خطا نمایش داده می‌شود.

## تصمیم ۴: ساختار پروژه و حفظ سازگاری CLI

- `Scada.Simulator` (کتابخانه جدید، بدون Avalonia): Domain، Configuration، Atomic Storage، State Store، Change Dispatcher، Application Service، Scenario و اتصال به Adapter.
- `Scada.Protocol.Iec104`: افزودن `Iec104StationServer` چند-Signal و Helper ساخت ASDU چند-Object؛ `Iec104SignalServer` تک‌Point و `Iec104ClientAdapter` بدون تغییر رفتار عمومی باقی می‌مانند تا تست‌های فاز قبل سبز بمانند.
- `Scada.RtuSimulator`: همان Executable قبلی؛ با آرگومان خالی یا `--gui`/`--config`/`--state` رابط Avalonia را اجرا می‌کند و با پرچم‌های Legacy (`--type`، `--interval-ms`، `--drop-after-ms`، `--restore-after-ms`، `--run-for-ms`، `--help` و ...) دقیقاً همان Console Legacy را اجرا می‌کند تا تست‌های Two-Process و CLI قبلی نشکنند. `OutputType` برابر `Exe` می‌ماند تا Logهای Legacy روی stderr قابل Redirect باشند.
- `Scada.ConsoleClient` بدون تغییر باقی می‌ماند (Console Client فقط‌خواندنی).

## نگاشت Quality (Preset به Flagهای IEC 104)

| Preset | Flagها | توضیح |
|---|---|---|
| Good | `Good (0)` | بدون Flag |
| Bad | `Invalid (IV)` | مقدار نامعتبر |
| Uncertain | `NotTopical (NT)` | مقدار نامعین/به‌روزنشده |
| CommunicationLost | `Invalid + NotTopical (IV+NT)` | قطع ارتباط با منبع |
| Stale | `NotTopical (NT)` | مقدار کهنه؛ در Wire با Uncertain یکسان است (Preset معنایی) |
| Substituted | `Substituted (SB)` | مقدار جایگزین دستی |
| OutOfRange | `Overflow (OV)` | خارج از محدوده |

Configuration و State می‌توانند Preset یا فهرست Flagها (مثل `Invalid, NotTopical`) را نگه دارند؛ نام Preset انتخابی حفظ می‌شود تا در GUI همان نام نمایش داده شود. فهرست Flag خام نیز پشتیبانی می‌شود.

## پیامدها

- دو پروژه جدید در Solution (`Scada.Simulator` و تست‌ها) و Packageهای Avalonia فقط در پروژه GUI/تست GUI.
- محدودیت‌های باقی‌مانده: بدون TLS/Auth، فقط IPv4، فقط یک Client هم‌زمان (`MaxOpenConnections=1`)، بدون Watchdog بیکاری، `Server.Stop()` بدون Timeout داخلی (ریسک ثبت‌شده)، GUI فقط Smoke Test Headless دارد نه تست بصری کامل، و ذخیره State روی دیسک محدود به سیستم‌عامل/دیسک محلی است.
- هیچ Command/Write صنعتی، Database، Historian، Alarm Engine، RBAC یا Web/Engineering UI اضافه نمی‌شود.
