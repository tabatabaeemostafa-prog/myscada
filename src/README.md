# ساختار کد فاز صفر

وضعیت: فاز صفر پیاده‌سازی و تست شده است (برای جزئیات معماری، انحرافات و محدودیت‌ها به `docs/plans/phase-0-architecture.md` و برای انتخاب کتابخانه به `docs/decisions/ADR-0002-iec104-library.md` مراجعه کنید).

## پیش‌نیاز

- SDK ‏.NET 10.0.404 (توسط `global.json` در ریشه مخزن Pin شده است؛ `rollForward: latestPatch`).
- ویندوز یا لینوکس؛ ساخت و تست‌ها در این محیط روی Windows انجام شده‌اند.
- کتابخانه `lib60870.NET 2.3.0` در `Scada.Protocol.Iec104` با مجوز GPL-3.0-only (یا مجوز تجاری از MZ Automation). تکلیف مجوز قبل از هر توزیع محصول باید طبق ADR-0002 بسته شود.

## ساختار

```text
src/
  Scada.Phase0.sln
  Scada.Core/                    قراردادهای Signal، Runner، فرمت خروجی، Config/Validator کلاینت (بدون وابستگی پروتکل)
  Scada.Protocol.Iec104/         Adapterهای Server/Client، Decoder کلاینت چند-Signal و EndpointClient روی lib60870.NET
  Scada.Simulator/               Domain، Storage (Atomic JSON) و Application Service شبیه‌ساز (بدون Avalonia/Socket)
  Scada.RtuSimulator/            اجرایی RTU Simulator: GUI Avalonia (پیش‌فرض) + Legacy CLI تک‌Signal
  Scada.ConsoleClient/           اجرایی IEC 104 Client/Master فقط‌خواندنی، Config-Driven و چند-Endpoint/چند-Signal
config/
  simulator.config.json          Configuration پیش‌فرض و اختصاصی شبیه‌ساز
  scada-client.config.json       Configuration پیش‌فرض و اختصاصی Console Client
tests/
  Scada.Protocol.Iec104.Tests/       تست‌های واحد Core، Mapper، Adapterها و Runner
  Scada.Phase0.IntegrationTests/     تست‌های Integration با TCP خام و اجرای دو پروسه
  Scada.Simulator.Tests/             Domain، Persistence، Application Service و IEC 104 Integration شبیه‌ساز
  Scada.Simulator.Gui.Tests/         ViewModel، Startup Args و Smoke Test Avalonia Headless
docs/
  decisions/ADR-0002-iec104-library.md
  decisions/ADR-0003-simulator-gui-and-file-storage.md
  decisions/ADR-0004-config-driven-read-only-client.md
  plans/phase-0-architecture.md
  plans/phase-0-simulator-gui.md
```

وابستگی NuGet پروتکل فقط در `Scada.Protocol.Iec104` است؛ بسته‌های Avalonia فقط در `Scada.RtuSimulator` و پروژه تست GUI هستند. `Scada.Core` هیچ ارجاعی به `lib60870.NET` یا هر اسمبلی حاوی `60870` ندارد (با تست هم بررسی می‌شود). مسیر `config/simulator.config.json` و `state/simulator.state.json` (که در `.gitignore` است) نسبت به Current Working Directory هستند.

## دستورات ساخت و تست

از ریشه مخزن (`C:\p\mysacada`):

```powershell
dotnet restore src\Scada.Phase0.sln
dotnet build src\Scada.Phase0.sln --configuration Release --no-restore
dotnet test src\Scada.Phase0.sln --configuration Release --no-build
```

برای Debug:

```powershell
dotnet build src\Scada.Phase0.sln --configuration Debug
dotnet test src\Scada.Phase0.sln --configuration Debug --no-build
```

پروژه‌های `src` دارای `TreatWarningsAsErrors=true` و Lock File هستند؛ پروژه‌های تست این دو تنظیم را ندارند.

## اجرا

### RTU Simulator با GUI (Avalonia)

اجرای بدون آرگومان یا با `--gui` پنجره GUI را باز می‌کند و `config/simulator.config.json` و `state/simulator.state.json` را نسبت به پوشه جاری می‌خواند:

```powershell
dotnet src\Scada.RtuSimulator\bin\Release\net10.0\Scada.RtuSimulator.dll
dotnet src\Scada.RtuSimulator\bin\Release\net10.0\Scada.RtuSimulator.dll --gui --config config\simulator.config.json --state state\simulator.state.json
```

- GUI وضعیت Running/Stopped، پورت TCP، وضعیت IEC 104، تعداد Client متصل، تعداد Signal فعال/Digital/Analog، آخرین خطا، آخرین تغییر/ذخیره را نشان می‌دهد؛ امکان جست‌وجو/فیلتر، ویرایش مقدار و Quality با Apply/Save/Reset/Reload/Start/Stop و مشاهده Log تغییرات (حداکثر 200 رکورد در حافظه) را دارد.
- نمایش Digital در GUI به‌صورت `OPEN (False)` / `CLOSED (True)` است؛ مقدار روی سیم IEC 104 و خروجی Console Client همان `True`/`False` می‌ماند.
- اگر فایل Configuration وجود نداشته باشد، یک Configuration پیش‌فرض Atomic ساخته می‌شود؛ فایل موجود هرگز خودکار بازنویسی نمی‌شود. State فقط آخرین مقدار/Quality/Timestamp هر Signal را نگه می‌دارد (بدون History) و در خطای فایل/دیسک، GUI خطا را نشان می‌دهد و برنامه متوقف نمی‌شود.
- ذخیره خودکار Debounce (پیش‌فرض 500ms) و دکمه Save فوری است؛ Auto-save پس از ۳ خطای پیاپی متوقف و با Save دستی موفق دوباره فعال می‌شود. Bind غیر Loopback هشدار `non_loopback_bind` می‌دهد.
- آرگومان‌های Legacy (`--type`، `--interval-ms`، `--run-for-ms`، `--help` و ...) دقیقاً همان Console Legacy تک‌Signal قبلی را اجرا می‌کنند.

Simulator Legacy (Digital، پیش‌فرض روی 127.0.0.1:2404):

```powershell
dotnet src\Scada.RtuSimulator\bin\Release\net10.0\Scada.RtuSimulator.dll --type digital --interval-ms 1000 --run-for-ms 10000
```

Client فقط‌خواندنی و Config-Driven (چند Endpoint و چند Signal):

```powershell
dotnet run --project src\Scada.ConsoleClient -- --config config/scada-client.config.json
dotnet src\Scada.ConsoleClient\bin\Release\net10.0\Scada.ConsoleClient.dll --config config\scada-client.config.json --run-for-ms 5000
```

- تنها ورودی آدرس/نوع Signalها فایل `--config` است؛ `--host`، `--port`، `--type`، `--ca` و `--ioa` حذف شده‌اند و با Exit 64 رد می‌شوند.
- Schema نسخه ۱ کلاینت: `schemaVersion: 1`، `endpoints[]` شامل `endpointId`، `host`، `port` و `signals[]`؛ هر Signal شامل `signalId` (یکتا در کل فایل)، `displayName`، `expectedKind` (`digital`/`analog`)، `commonAddress`، `informationObjectAddress` (در هر Endpoint یکتا)، `acceptedTypeIds` (`30` برای Digital و `36` برای Analog) و `enabled`.
- هر دو فایل Runtime جدا هستند: شبیه‌ساز فقط `config/simulator.config.json` و کلاینت فقط `config/scada-client.config.json` را می‌خواند؛ هیچ‌کدام شکل فایل دیگری را نمی‌پذیرند.
- برای هر Endpoint یک اتصال مستقل برقرار می‌شود و دقیقاً یک General Interrogation برای همان Endpoint ارسال می‌شود (نه برای هر Signal). همه ASDUها و همه Information Objectها (SQ=0 و SQ=1 چندشیئی) Decode می‌شوند و نگاشت با کلید `(EndpointId, CommonAddress, InformationObjectAddress)` انجام می‌شود. TypeIDهای پشتیبانی‌شده: `30 M_SP_TB_1`، `36 M_ME_TF_1`، `100 C_IC_NA_1`.
- Signalهای ناموجود/غیرفعال در Config کلاینت با `unmapped_signal`، TypeID ناسازگار با `type_mismatch`، TypeID بدون Decoder با `unsupported_type`، خطای ساختاری با `decode_failed`، پاسخ منفی با `protocol_negative_response` و داده Test با `test_data_received` (فقط در Snapshot تست، بدون Sample عملیاتی) Log می‌شوند. Logهای Warn/Error شامل فیلدهای قراردادی `level`، `event_name`، `endpoint_id`، `type_id`، `cause_of_transmission`، `test_flag`، `negative_flag`، `common_address`، `ioa`، `signal_id`، `expected_kind`، `actual_kind`، `expected_type_ids`، `actual_type_id` و `reason` هستند.
- تغییر Contract کلاینت در `docs/decisions/ADR-0004-config-driven-read-only-client.md` ثبت شده است.

نمونه Simulator Legacy برای قطع/وصل عمدی (مسیر Legacy شبیه‌ساز بدون تغییر است):

```powershell
dotnet src\Scada.RtuSimulator\bin\Release\net10.0\Scada.RtuSimulator.dll --type analog --initial 12.5 --quality invalid --drop-after-ms 3000 --restore-after-ms 3500 --run-for-ms 9000
```

گزینه‌ها و پیش‌فرض‌ها با `--help` در هر دو اجرایی نمایش داده می‌شوند.

## قرارداد خروجی Client

- `stdout` فقط شامل خطوط ماشین‌خوان `SAMPLE|...` و `STATE|...` است؛ همه Logها به `stderr` می‌روند. خروجی کتابخانه که ممکن است روی `Console.Out` بنویسد ایزوله شده است.
- نمونه خط Sample (کلید ثابت هر رکورد `endpoint_id`، `signal_id`، آدرس IEC 104 و مقدار است):

```text
SAMPLE|endpoint_id=RTU-001|signal_id=RTU-001.FEEDER-01.BREAKER.STATUS|display_name=Feeder 01 Breaker Status|type=Digital|common_address=1|information_object_address=1001|value=True|quality=Good|src=2026-12-26T10:00:00.000Z|recv=2026-12-26T10:00:00.120Z|state=Connected|reason=Initial
SAMPLE|endpoint_id=RTU-001|signal_id=RTU-001.FEEDER-01.CURRENT_A|display_name=Feeder 01 Current A|type=Analog|common_address=1|information_object_address=2001|value=42.25|quality=Good|src=2026-12-26T10:00:05.000Z|recv=2026-12-26T10:00:05.120Z|state=Connected|reason=Spontaneous
```

- نمونه خط State:

```text
STATE|endpoint_id=RTU-001|state=Connected|attempt=0|reason=connected
```

- ترتیب فیلدها ثابت و مقادیر با `InvariantCulture` قالب‌بندی می‌شوند؛ Timestampها UTC با فرمت `yyyy-MM-ddTHH:mm:ss.fffZ` هستند. داده Test هرگز خط `SAMPLE` عملیاتی تولید نمی‌کند و فقط با رویداد `test_data_received` در `stderr` ثبت می‌شود.
- کاراکترهای کنترلی و جداکننده `|` در فیلدهای متنی Sanitize می‌شوند تا هر رکورد در یک خط باقی بماند.
- کدهای خروج Client: `0` توقف تمیز، `2` اتمام Retryها، `1` خطای Runtime، `64` آرگومان/Configuration نامعتبر یا فایل Config مفقود/خراب. در خطای Config، `stdout` خالی می‌ماند و پیام روی `stderr` نوشته می‌شود.
- کدهای خروج Simulator: `0` توقف تمیز، `1` خطای Runtime، `64` آرگومان نامعتبر.

## محدودیت‌ها و نکات امنیتی فاز صفر

- **بدون TLS و بدون Authentication**: هر دو طرف فقط برای Loopback یا شبکه آزمایشی ایزوله مناسب‌اند. Bind پیش‌فرض `127.0.0.1` است و Bind غیر Loopback در مسیر Legacy و GUI هشدار `non_loopback_bind` ثبت می‌کند.
- **GUI فقط Simulator**: GUI از فقط‌خواندنی بودن خارج نمی‌شود؛ هیچ Command/Write/Setpoint یا اتصال مستقیم به PLC/تجهیز ندارد و فقط با `SimulatorApplicationService` کار می‌کند. فایل‌های JSON بزرگ‌تر از 16 MiB رد می‌شوند و مسیر Config و State باید متفاوت باشد.
- **فقط IPv4** و **فقط یک Client هم‌زمان** (`MaxOpenConnections=1`)؛ Client اضافی رد می‌شود.
- **بدون Watchdog بیکاری/STARTDT** روی اتصال باز؛ Client خودش T3 Keepalive می‌فرستد، اما Server اتصال ساکت را قطع نمی‌کند.
- **فقط دو نوع داده**: `M_SP_TB_1 (30)` و `M_ME_TF_1 (36)` و فقط General Interrogation (`C_IC_NA_1=100`). هیچ Command، Write یا Setpoint در API عمومی Adapterها وجود ندارد.
- **محدودیت‌های کلاینت Config-Driven**: در فاز صفر فقط TypeIDهای 30، 36 و 100 Decode می‌شوند؛ `acceptedTypeIds` فقط 30 برای Digital و 36 برای Analog است؛ Host باید IPv4 باشد؛ GI برای هر Endpoint با CA اولین Signal پیکربندی‌شده ارسال می‌شود و در صورت وجود چند CA در یک Endpoint فقط همان CA با یک GI اولیه پرس‌وجو می‌شود (داده Spontaneous همه CAها نگاشت می‌شود). داده Test فقط در Snapshot تست نگهداری می‌شود و وارد State عملیاتی نمی‌شود؛ بدون TLS/Authentication و بدون Database/Historian/Command/Write است.
- **رفتار خودکار کتابخانه**: lib60870 برای بعضی ASDUهای غیرمنتظره پاسخ خودکار می‌دهد (مثلاً `UNKNOWN_CAUSE_OF_TRANSMISSION` منفی برای COT غیرمنتظره روی Typeهای 100–103/105 و `ACTIVATION_CON` مثبت برای `C_TS_TA_1=107`). این پاسخ‌ها حالت پردازش را تغییر نمی‌دهند، اما قابل حذف/تغییر در لایه ما نیستند و در `docs/plans/phase-0-architecture.md` ثبت شده‌اند.
- **Timeout اتصال/توقف کتابخانه**: توقف `Server` به‌صورت مستقل Timeout ندارد؛ بستن سمت Client با Timeout محدود انجام می‌شود.
- **بدون Idle Timeout اتصال‌های نیمه‌باز** و بدون احراز هویت فریم‌ها؛ امنیت به مرز شبکه واگذار شده است.
- **License Gate**: استفاده در فاز صفر داخلی/ارزیابی است؛ توزیع محصول نیازمند مجوز تجاری یا انتشار GPL-3.0 است (ADR-0002). هیچ CI برای اعمال این Gate وجود ندارد و باید در فرایند انتشار بررسی شود.
- تست‌ها فقط روی Windows اجرا شده‌اند و پروژه‌های تست Lock File ندارند.
