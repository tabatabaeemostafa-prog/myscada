# طرح تغییر فاز صفر: RTU Simulator با GUI و ذخیره‌سازی فایل

- وضعیت: پیاده‌سازی و تست‌شده (تکمیل‌شده در ۲۰۲۶-۱۲-۳۰)
- مبنا: `docs/plans/phase-0-architecture.md`، `docs/decisions/ADR-0002-iec104-library.md`، `docs/decisions/ADR-0003-simulator-gui-and-file-storage.md`، `AGENTS.md`
- محدوده: فقط RTU Simulator؛ Console Client فقط‌خواندنی و قرارداد `SAMPLE|`/`STATE|` آن بدون تغییر می‌ماند.

## ۱. معماری لایه‌ها

```text
GUI (Avalonia, پروژه Scada.RtuSimulator)
  ↓ فقط از طریق ViewModel و SimulatorApplicationService
Simulator Application Service (Scada.Simulator/Application)
  ↓                    ↓                         ↓
Signal State Store   Change Event Dispatcher    Atomic JSON File Store
  (منبع مقدار جاری)    ↓                           (Config/State جدا)
                    Iec104StationServer (Scada.Protocol.Iec104)
                        ↓ lib60870.NET
                    IEC 60870-5-104
```

- Domain (`Scada.Simulator/Domain`) هیچ وابستگی به Avalonia، Socket یا lib60870 ندارد.
- Persistence (`Scada.Simulator/Storage`) فقط JSON/فایل می‌شناسد و منطق IEC 104 ندارد.
- Protocol Adapter (`Iec104StationServer`) فقط `PointConfiguration`/`StationPoint` و مقادیر IEC را می‌شناسد و به GUI و Storage وابسته نیست.
- `SimulatorApplicationService` تنها مسیر تغییر مقدار/Quality است: Validate → State Store → Dispatcher → IEC 104 Adapter → Log → Auto-save.

## ۲. Domain و قواعد اعتبارسنجی

- `SimulatorConfig`: `schemaVersion=1`، `simulatorName`، `bindAddress` (پیش‌فرض `127.0.0.1`)، `tcpPort`، `addressRanges` (`digital`/`analog`: CA، startIoa، endIoa)، `scenario` (`enabled`، `intervalMs`)، `signals[]`.
- رنج پیش‌فرض: Digital `CA=1, IOA 1001..1999`, TypeId 30؛ Analog `CA=1, IOA 2001..2999`, TypeId 36. رنج‌ها از Configuration خوانده می‌شوند و در کد ثابت نیستند.
- قواعد هر Signal: `signalId` غیرخالی و یکتا؛ `(CA, IOA)` یکتا در کل Configuration؛ CA در `1..65535`؛ IOA در `0..16777215` (24-bit IEC 104)؛ Digital فقط TypeId 30 و داخل رنج Digital؛ Analog فقط TypeId 36 و داخل رنج Analog؛ دو رنج در صورت داشتن CA یکسان نباید هم‌پوشانی داشته باشند.
- خطای آدرس شامل `signalId`، `ca`، `ioa`، `typeId` و رنج مورد انتظار است. Configuration نامعتبر با `SimulatorConfigurationException` و پیام واضح رد می‌شود و باعث Crash نمی‌شود.
- Analog: `minValue`/`maxValue` متناهی با `min <= max`، `initialValue` داخل محدوده و قابل نمایش به‌صورت Short Float (32-bit)، `decimals` در `0..6`؛ ورود NaN/Infinity/خارج از محدوده/غیرعددی رد می‌شود؛ مقدار معتبر به تعداد رقم اعشار Config گرد می‌شود.
- Digital: مقدار `true/false`؛ نمایش GUI با نگاشت داخلی `OPEN (False)` / `CLOSED (True)`.
- `enabled=false`: Signal در GI و Spontaneous ارسال نمی‌شود و تغییر آن از Application Service رد می‌شود (با پیام واضح)؛ در فهرست GUI نمایش داده می‌شود.
- هیچ ثابت `MaximumSignals` وجود ندارد. محدودیت‌های واقعی: فضای آدرس 24-bit IOA و 16-bit CA، ظرفیت ASDU (Chunking)، حافظه/CPU، یک Client هم‌زمان، و ظرفیت GUI. 100 Signal در تست‌ها پوشش داده می‌شود.

## ۳. فایل‌ها

### Configuration — `config/simulator.config.json`

```json
{
  "schemaVersion": 1,
  "simulatorName": "RTU-001-Simulator",
  "bindAddress": "127.0.0.1",
  "tcpPort": 2404,
  "addressRanges": {
    "digital": { "commonAddress": 1, "startIoa": 1001, "endIoa": 1999 },
    "analog":  { "commonAddress": 1, "startIoa": 2001, "endIoa": 2999 }
  },
  "scenario": { "enabled": false, "intervalMs": 1000 },
  "signals": [
    { "signalId": "RTU-001.FEEDER-01.BREAKER.STATUS", "displayName": "Feeder 01 Breaker Status", "kind": "digital", "commonAddress": 1, "ioa": 1001, "typeId": 30, "initialValue": false, "quality": "good", "enabled": true },
    { "signalId": "RTU-001.FEEDER-01.CURRENT_A", "displayName": "Feeder 01 Current A", "kind": "analog", "commonAddress": 1, "ioa": 2001, "typeId": 36, "initialValue": 0.0, "minValue": 0.0, "maxValue": 1000.0, "decimals": 2, "quality": "good", "enabled": true }
  ]
}
```

اگر فایل Configuration در مسیر پیش‌فرض وجود نداشته باشد، GUI یک Configuration پیش‌فرض (شامل یک Digital و یک Analog) با نوشتن Atomic ایجاد می‌کند و پیام اطلاع‌رسانی ثبت می‌کند. Configuration موجود هرگز خودکار بازنویسی نمی‌شود.

### Runtime State — `state/simulator.state.json`

```json
{
  "schemaVersion": 1,
  "lastSaveTimestamp": "2026-12-30T10:00:00.000Z",
  "signals": [
    {
      "signalId": "RTU-001.FEEDER-01.BREAKER.STATUS",
      "value": false,
      "quality": "Good",
      "sourceTimestamp": "2026-12-30T09:59:59.000Z",
      "lastChangedAt": "2026-12-30T09:59:59.000Z",
      "lastUpdatedAt": "2026-12-30T09:59:59.000Z"
    }
  ]
}
```

- فقط آخرین وضعیت؛ هیچ آرایه تاریخچه/Series وجود ندارد. State برای Signalهایی که در Configuration فعلی نیستند نادیده گرفته می‌شود.
- State ناقص/خراب: تلاش برای `simulator.state.json.bak`؛ در صورت نامعتبر بودن هر دو، شروع با Initial Valueها و نمایش خطا/هشدار. فایل Configuration دست‌نخورده می‌ماند.
- `Reset`: بازگشت Signal انتخاب‌شده به آخرین State ذخیره‌شده معتبر روی دیسک، وگرنه Initial Value/Quality.
- `Reload`: خواندن دوباره Config و State؛ اگر Config نامعتبر باشد Runtime فعلی حفظ و خطا نشان داده می‌شود.
- `Restart`: در Initialize، برای هر Signal اگر State معتبر سازگار با Config بود همان بازیابی می‌شود، وگرنه Initial Value.

## ۴. Application Service و رفتارها

- `InitializeAsync(autoStart)`: بارگذاری Config (یا ساخت پیش‌فرض) → بارگذاری State با Backup Recovery → ساخت `SignalStateStore` و `Iec104StationServer` → اشتراک Dispatcher → (اختیاری) Start سرور و Scenario.
- `ApplyDigital` / `ApplyAnalog` / `ApplyQuality` / `Apply`: Validate → به‌روزرسانی فوری State Store → ایجاد `SignalChange` → Publish در Dispatcher (Adapter مقدار را Spontaneous می‌فرستد؛ GUI رویداد می‌گیرد) → ثبت Log → زمان‌بندی Auto-save با Debounce.
- `StartServerAsync`/`StopServerAsync`: Start/Stop سرور IEC 104 و Scenario؛ خطای Bind (پورت اشغال و ...) به‌صورت `LastError` نمایش داده می‌شود و برنامه متوقف نمی‌شود.
- `SaveStateAsync`: ذخیره فوری Atomic؛ `SaveCount` برای تست؛ خطا به `StorageException` و `LastError`/Log تبدیل می‌شود.
- Retry ذخیره خودکار محدود است (حداکثر ۳ خطای پیاپی، سپس توقف `auto_save_suspended` تا Save دستی موفق)؛ خطاهای Permission/IO/Disk Full/نوع فایل بیش از 16 MiB بدون Crash گزارش می‌شوند. خواندن از `.bak` فایل اصلی خراب را ترمیم می‌کند تا زنجیره Backup خراب نشود. لغو عملیات نوشتن به‌جای `StorageException` به‌صورت `OperationCanceledException` منتشر می‌شود.
- `ResetSignalAsync(signalId)`، `ReloadAsync()`، `FlushPendingSaveAsync()` و `DisposeAsync()` (توقف Scenario/سرور + Flush ذخیره معلق با Timeout محدود). اگر خواندن State هنگام Reset خطای IO بدهد، Reset بدون تغییر Runtime لغو می‌شود. `ReloadAsync` هر دو Gate را قبل از توقف Scenario می‌گیرد تا لغو آن Runtime را نیمه‌تغییر رها نکند و در صورت لغو/خطا Runtime ساخته‌شده آزاد می‌شود. مسیر Config و State باید متفاوت باشند.
- بستن پنجره در GUI ابتدا به‌صورت Async سرویس را Dispose می‌کند و سپس `desktop.Shutdown()` را صدا می‌زند تا UI Thread روی I/O قفل نشود.
- `GetStatus()`: Running/Stopped، Port، ConnectedClients (`OpenConnections`)، ActiveSignals، DigitalCount، AnalogCount، LastError، LastChange، LastSave، ConfigPath، StatePath.

## ۵. IEC 104 چند-Signal

- `Iec104StationServer` (جدید در `Scada.Protocol.Iec104`):
  - GI معتبر (`C_IC_NA_1`, COT=ACTIVATION, Test=false, Negative=false, CA از CAهای Config، QOI=20): `ACT_CON` → ASDUهای شامل همه Signalهای فعال همان CA (گروه‌بندی `(CA, TypeId)`، مرتب بر اساس IOA، Chunk بر اساس فضای ASDU) → `ACT_TERM`. GI و `PublishChange` با `_sendGate` سریال می‌شوند تا تغییر هم‌زمان با GI باعث ارسال Follow-up کامل یا Duplicate نشود: یا تغییر داخل Snapshot GI دیده می‌شود یا بعد از GI دقیقاً یک ASDU تک‌Object با COT=SPONTANEOUS ارسال می‌شود.
  - `PublishChange`: به‌روزرسانی Map مقدار؛ اگر اتصال فعال (ثبت‌شده در GI) وجود دارد ارسال ASDU تک‌Object با COT=SPONTANEOUS؛ در غیر این صورت فقط ذخیره برای GI بعدی.
  - سایر ASDUها: ثبت در تاریخچه محدود 64تایی و رد بدون پاسخ/تغییر وضعیت (همان رفتار `Iec104SignalServer`)؛ فقط یک اتصال (`MaxOpenConnections=1`).
  - `ReplaceAll`: جایگزینی Snapshot (برای Reload) بدون ارسال Spontaneous.
  - Bind غیر Loopback در GUI/Application Service نیز هشدار `non_loopback_bind` ثبت می‌کند و در `LastError` (در صورت خالی بودن) نمایش می‌دهد.
- `Iec104ClientAdapter` موجود بدون تغییر رفتار: چون Mapper همه Objectهای ASDU را بررسی و IOA هدف را پیدا می‌کند، GI چند-ASDU و Signalهای متعدد برای Client تک‌Point Console کار می‌کند. `ACT_TERM` فقط بعد از همه ASDUها ارسال می‌شود.

## ۶. GUI (Avalonia)

- `MainWindow`:
  - نوار وضعیت: Running/Stopped، TCP Port، وضعیت IEC 104، تعداد Client متصل، تعداد Signal فعال، تعداد Digital/Analog، آخرین خطا، آخرین تغییر، آخرین Save.
  - دکمه‌ها: Start / Stop / Save / Reload / Reset Selected / Apply.
  - جست‌وجوی متنی و فیلتر All/Digital/Analog روی فهرست Signal (Dynamic؛ بدون تعداد ثابت).
  - فهرست ستون‌دار: SignalId، DisplayName، Kind، Value، Quality، IOA، TypeId، Enabled.
  - پنل جزئیات/ویرایش Signal انتخاب‌شده: همه فیلدها (SignalId، DisplayName، Kind، Value، Quality، Source Timestamp، Simulator/Updated Timestamp، CA، IOA، TypeId، Enabled، Last Changed) + ویرایشگر Digital (`OPEN (False)`/`CLOSED (True)`)، ویرایشگر Analog (TextBox)، انتخابگر Quality (Presetها) و نمایش خطای Validation.
  - Log تغییرات (حداکثر 200 رکورد در حافظه): زمان، Signal، مقدار/Quality جدید، علت و خطاهای Storage.
- ViewModel فقط از BCL استفاده می‌کند (`INotifyPropertyChanged`، `ObservableCollection`، `ICommand` دستی). رویدادهای سرویس با یک Dispatcher تزریقی (در برنامه واقعی `Dispatcher.UIThread.Post`، در تست‌ها Immediate) به UI می‌رسند.
- Smoke Testها با `Avalonia.Headless.XUnit` پنجره واقعی را بدون Display باز می‌کنند و وجود کنترل‌های Status/فهرست/ویرایشگر و 100 Signal را بررسی می‌کنند؛ تست‌های کامل Domain/Integration به Avalonia وابسته نیستند.

## ۷. طرح تست

- `tests/Scada.Simulator.Tests`:
  - Domain: تغییر Digital false→true و true→false، Analog معتبر، رد NaN/Infinity/خارج از محدوده/گرد کردن اعشار، تغییر Quality (همه Presetها)، ایجاد Change Event، Timestamp معتبر/UTC/میلی‌ثانیه، SignalId تکراری، Duplicate `(CA, IOA)`، ناسازگاری Kind/TypeId، IOA نامعتبر (منفی/بیش از 24-bit)، خارج از رنج، رنج‌های هم‌پوشان، Signal غیرفعال.
  - تعداد Signal: 1، 2، 10، 100 (Load، فهرست، تغییر مستقل، GI، Change Event صحیح)، عدم وجود محدودیت مصنوعی (بارگذاری 250 Signal و رنج بزرگ‌تر).
  - Persistence: Load Config، Save/Reload State، نبودن فایل State، JSON خراب + Recovery از Backup، فایل موقت ناقص، Atomic Replace، خطای Permission، خطای IO/Disk Full شبیه‌سازی‌شده، Schema Version/رد نسخه جدیدتر، عدم ذخیره History، عدم تغییر Config هنگام Save، Auto-save Debounce، Reset، Reload، Restart recovery.
  - IEC 104 Integration: GI مقدار اولیه Digital/Analog، تغییر Digital/Analog از Application Service → Spontaneous، حفظ Quality/Timestamp، 100 Signal در GI، قطع/وصل و Reconnect، توقف/Shutdown تمیز، عدم ارسال Command (TypeIDهای Command در سرور خام/Adapter ارسال نشوند)، بررسی پیام‌های غیرمجاز.
- `tests/Scada.Simulator.Gui.Tests`: تست ViewModel (Status، فیلتر/جست‌وجو، Apply Digital/Analog، نمایش Validation Error، Save/Reset/Reload، نمایش خطای Storage، Log تغییرات، 100 Signal) + Smoke Test پنجره با Avalonia.Headless.
- تست‌های قبلی (209 Unit + 40 Integration) باید بدون تغییر سبز بمانند.

## ۸. خارج از محدوده (تکرار الزام)

Historian، Database، Trend تاریخی، Web Operator، Engineering Desktop، SLD، Object Designer، چند Site، RBAC، Authentication، TASE.2/ICCP، Command/Write، Alarm Engine، HA، Cloud، کنترل تجهیز واقعی.

## ۹. نتیجه پیاده‌سازی و تست (۲۰۲۶-۱۲-۳۰)

- SDK: .NET `10.0.404`؛ GUI: Avalonia UI `11.3.24`؛ کتابخانه IEC 104: `lib60870.NET 2.3.0` (GPL-3.0-only با تأیید موقت کاربر).
- کتابخانه جدید `src/Scada.Simulator` (Domain/Storage/Application)، پروژه GUI در `src/Scada.RtuSimulator` (Avalonia + حفظ Legacy CLI در `LegacySimulatorCli.cs`)، آداپتور `Iec104StationServer` در `src/Scada.Protocol.Iec104` و دو پروژه تست جدید.
- دستورهای اجراشده: `dotnet restore src\Scada.Phase0.sln`، `dotnet build src\Scada.Phase0.sln --configuration Release --no-restore` (۰ Warning / ۰ Error) و `dotnet test src\Scada.Phase0.sln --configuration Release --no-build`.
- نتایج تست Release:
  - `Scada.Protocol.Iec104.Tests` (شامل تست‌های Core/Mapper/Adapter/Runner قبلی): 209/209 Passed.
  - `Scada.Phase0.IntegrationTests` (شامل Two-Process و Console Client قبلی): 40/40 Passed.
  - `Scada.Simulator.Tests`: 88/88 Passed (Domain، 1/2/10/100/300 Signal، Persistence، Application Service، IEC 104 Integration با Master خام).
  - `Scada.Simulator.Gui.Tests`: 23/23 Passed (ViewModel، Startup Args، 3 Smoke Test واقعی Avalonia Headless).
- مجموع: 360 تست سبز، ۰ ناموفق.
- محدودیت‌های باقی‌مانده: بدون TLS/Auth، فقط IPv4، یک Client هم‌زمان، بدون Watchdog بیکاری، `Server.Stop()` کتابخانه بدون Timeout داخلی، لاگ GUI فقط تشخیصی/درون‌حافظه‌ای و ماندگار نیست، پاسخ‌های خودکار معدودی از lib60870 قابل حذف نیستند، GUI تست بصری کامل ندارد و Smoke Headless دارد.
- ریسک‌ها: مجوز GPL کتابخانه باید قبل از توزیع تجاری حل شود؛ Bind غیر Loopback بدون احراز هویت فقط برای شبکه آزمایشی ایزوله مناسب است؛ وابستگی Avalonia 11.3.24 باید در به‌روزرسانی‌های آینده هم‌راستا بماند.
- گام بعدی پیشنهادی: تأیید بصری GUI روی دسکتاپ با Console Client/Client واقعی، سپس اضافه‌کردن Command/Control در فاز بعد فقط با Authorization/Audit و Interlock (فعلاً خارج از محدوده).
