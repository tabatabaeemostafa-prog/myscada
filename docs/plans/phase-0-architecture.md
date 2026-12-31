# طرح معماری فاز صفر: IEC 60870-5-104 Console

- وضعیت: تصویب‌شده و پیاده‌سازی‌شده در فاز صفر؛ Debug و Release هر دو Build و تست شده‌اند (جزئیات انحرافات در بخش ۱۶)
- مبنای سند: `docs/plans/phase-0-iec104-console.md`، `docs/decisions/ADR-0001-csharp-dotnet-unified-stack.md`، `docs/decisions/ADR-0002-iec104-library.md`، `src/README.md`، `AGENTS.md`
- دامنه: یک Point آزمایشی، دو Process مستقل، Read-only، بدون ذخیره‌سازی

## ۱. فایل‌های موجود (بررسی‌شده)

- `AGENTS.md`: قواعد معماری، timeout اجباری، retry محدود و قابل مشاهده، ممنوعیت Write بدون مجوز و Audit، دستورات Verification.
- `docs/plans/phase-0-iec104-console.md`: دامنه، معیارهای پذیرش، سناریوهای تست و خارج از محدوده.
- `docs/decisions/ADR-0001-csharp-dotnet-unified-stack.md`: انتخاب C# و .NET برای کل زنجیره.
- `docs/decisions/ADR-0002-iec104-library.md`: انتخاب `lib60870.NET 2.3.0` (GPL-3.0-only) فقط در Adapter و تکلیف License Gate.
- `src/README.md`: ساختار هدف Solution؛ هنوز هیچ سورس، Solution یا تستی وجود ندارد.
- `docs/project-scope.md` و `docs/research/*`: فقط زمینه پروژه؛ در این فاز استفاده نمی‌شوند.

## ۲. تصمیم‌های پایه

- **SDK/TFM:** `net10.0` برای همه پروژه‌ها؛ Solution در `src/Scada.Phase0.sln` (طبق ساختار هدف `src/README.md`).
- **کتابخانه پروتکل:** فقط `lib60870.NET 2.3.0` در `Scada.Protocol.Iec104`؛ `Scada.Core` و پروژه‌های تست Protocol به آن ارجاع نمی‌دهند (تست‌های Adapter از طریق Same-Assembly/InternalsVisibleTo یا تست مستقیم Adapter).
- **License Gate:** پیش از هر توزیع/انتشار محصول (Binary یا SaaS) باید مجوز تجاری MZ Automation یا انتشار GPL-3.0 تصمیم‌گیری و در ADR جدید ثبت شود؛ تا آن زمان فقط استفاده داخلی/ارزیابی. هیچ کد GPL کپی یا ویرایش نمی‌شود؛ فقط بسته NuGet رسمی.
- **Point واحد (ثابت فاز صفر):**

| نوع | SignalId | CA | IOA | TypeID | Value |
|---|---|---:|---:|---|---|
| Digital | `SignalId("RTU-001","FEEDER-01.BREAKER.STATUS")` | 1 | 1001 | `M_SP_TB_1 = 30` | bool |
| Analog | `SignalId("RTU-001","FEEDER-01.CURRENT_A")` | 1 | 1001 | `M_ME_TF_1 = 36` | float/double |

- **انتخاب Point:** در Simulator Legacy با `--type digital|analog` و CA/IOA پیش‌فرض؛ در Client جدید فقط از طریق `config/scada-client.config.json` (چند Endpoint/چند Signal) طبق `ADR-0004`. مدل تک‌Point و `Iec104ClientAdapter` برای سازگاری و تست‌های موجود حفظ شده‌اند.
- **زمان:** `TimeProvider` (از BCL) تزریق می‌شود؛ Source از CP56Time2a، Receive از TimeProvider؛ تمام مقادیر UTC.

## ۳. ساختار Solution و مسئولیت پروژه‌ها

```text
src/Scada.Phase0.sln
src/Scada.Core/                 قراردادها، AcquisitionRunner، Formatter، Config/Validator کلاینت — بدون lib60870
src/Scada.Protocol.Iec104/      Adapter کلاینت، EndpointClient/Decoder چند-Signal، Mapper، SignalServer — تنها پروژه دارای lib60870.NET
src/Scada.RtuSimulator/         برنامه Executable نقش IEC104 Server (Outstation)
src/Scada.ConsoleClient/        برنامه Executable نقش IEC104 Client (Master) Config-Driven
tests/Scada.Protocol.Iec104.Tests/
tests/Scada.Phase0.IntegrationTests/
```

ارجاعات: `RtuSimulator` و `ConsoleClient` → `Scada.Core` و `Scada.Protocol.Iec104`؛ `Protocol.Iec104` → `Scada.Core`؛ تست‌ها → پروژه‌های تحت تست. `Scada.Core` هیچ PackageReference به lib60870 ندارد و فقط BCL.

## ۴. قراردادهای `Scada.Core`

```csharp
public readonly record struct SignalId(string RtuId, string PointId);        // هر دو غیرخالی و trimشده
public enum ValueType { Digital, Analog }
public readonly record struct SignalValue(ValueType Type, bool Digital, double Analog);
    // کارخانه‌ها: SignalValue.FromDigital(bool)، SignalValue.FromAnalog(double)؛ ناسازگاری Type خطای برنامه‌نویسی است
[Flags] public enum SignalQuality { Good=0, Invalid=1, NotTopical=2, Substituted=4, Blocked=8, Overflow=16 }
public enum SignalChangeReason { Initial, Interrogated, Spontaneous, Periodic, Unknown }
public enum CommunicationState { Disconnected, Connecting, Connected, Reconnecting, Failed, Stopped }
public sealed record SignalSample(SignalId SignalId, SignalValue Value, SignalQuality Quality,
    DateTimeOffset SourceTimestamp, DateTimeOffset ReceiveTimestamp,
    CommunicationState CommunicationState, SignalChangeReason ChangeReason);
public sealed record PointConfiguration(SignalId SignalId, int CommonAddress, int InformationObjectAddress,
    int TypeId, ValueType ValueType);                 // TypeId تنها 30 یا 36
public sealed record Iec104ConnectionOptions(string Host, int Port, PointConfiguration Point,
    TimeSpan ConnectTimeout, TimeSpan StartDtTimeout, TimeSpan GiTimeout, TimeSpan T3KeepAlive,
    int MaxRetries, TimeSpan RetryBaseDelay, TimeSpan RetryMaxDelay, int MaxQueuedSamples);
public interface IPhase0Log {
    void Info(string eventName, IReadOnlyDictionary<string, object?> fields);
    void Warn(string eventName, IReadOnlyDictionary<string, object?> fields);
    void Error(string eventName, Exception? ex, IReadOnlyDictionary<string, object?> fields);
}
// TimeProvider از System.TimeProvider استفاده می‌شود؛ در تست‌ها FakeTimeProvider دستی/بدون Dependency جدید.
```

قواعد: `Iec104ConnectionOptions` در سازنده/Validator مقادیر Port (1..65535)، CA (1..65535)، IOA (Broken: 0..16777215 در IEC104؛ در فاز صفر 0..65535 قابل قبول)، Timeoutهای مثبت، MaxRetries ≥ 0، BaseDelay > 0، MaxDelay ≥ BaseDelay را اعتبارسنجی می‌کند. `SignalQuality.Good = 0` یعنی مقدار بدون Flag خطا؛ ذخیره‌سازی کیفیت به‌صورت Bitmask. `SignalSample` فقط برای Point پیکربندی‌شده تولید می‌شود.

`IPhase0Log` باید EventName ثابت و Fieldهای ساختاریافته داشته باشد؛ Log به `stderr` می‌رود تا `stdout` فقط SAMPLE/STATE بماند و مقادیر حساس یا CR/LF خام در Log تزریق نشود.

## ۵. قرارداد Adapter و پیاده‌سازی IEC104

```csharp
public interface ISignalClient : IAsyncDisposable {
    CommunicationState State { get; }
    event EventHandler<SignalSample>? SampleReceived;
    event EventHandler<CommunicationState>? StateChanged;
    Task ConnectAsync(CancellationToken ct);            // TCP + STARTDT با Timeout
    Task RequestInitialValuesAsync(CancellationToken ct); // General Interrogation
    Task WaitForDisconnectAsync(CancellationToken ct);  // تا قطع اتصال یا Cancel
    Task DisconnectAsync(CancellationToken ct);         // STOPDT/Close با Timeout
}
```

- `ISignalClient` هیچ متد Command/Write/Setpoint ندارد؛ `Iec104ClientAdapter` پیاده‌سازی تک‌Point و `Iec104EndpointClient` پیاده‌سازی Config-Driven چند-Signal (طبق `ADR-0004`) هستند و هیچ API عمومی Command را حتی به‌صورت internal-exposed ارائه نمی‌دهند.
- `Iec104ClientAdapter`: پوشش `lib60870.Connection`؛ نگاشت رویدادهای received ASDU به `SignalSample`، مدیریت STARTDT/STOPDT، Test/Keepalive طبق T3، Timeout اتصال/STARTDT، و لغو با `CancellationToken`. Callbackهای کتابخانه در صف محدود (`MaxQueuedSamples`) به Async جریان تبدیل می‌شوند تا Backpressure و عدم انفجار حافظه حفظ شود؛ در صورت پر شدن صف، Sample جدید Drop و Log می‌شود.
- `Iec104AsduMapper`: فقط TypeID 30 و 36 برای CA/IOA پیکربندی‌شده؛ Decode/Encode دوطرفه؛ Quality bits (IV→Invalid، NT→NotTopical، SB→Substituted، BL→Blocked، OV→Overflow)؛ CP56Time2a→UTC؛ COT: GI اولیه→`Initial`، GIهای بعدی→`Interrogated`، Spontaneous→`Spontaneous`، Periodic→`Periodic`، سایر→`Unknown`. هر ASDU نامعتبر/بریده/TypeID ناشناس یا CA/IOA غیرمنتظره با `TryDecode=false` و Log رد می‌شود و هرگز Exception به بالای مرز Adapter نمی‌رسد.
- `Iec104SignalServer`: پوشش `lib60870.Server`؛ سه Callback ثبت می‌شود: `InterrogationHandler` (فقط GI معتبر: `C_IC_NA_1`، COT=ACTIVATION، Test=false، Negative=false، CA منطبق، QOI=20؛ سایر فراخوانی‌ها از جمله DEACTIVATION و TypeID 105 با Log `interrogation_rejected` رد می‌شوند)، `ASDUHandler` (ثبت TypeID در تاریخچه محدود ۶۴تایی، Log با throttle و رد بدون Echo/تأیید) و `ConnectionEventHandler` (پاک‌کردن اتصال فعال در INACTIVE/CLOSED). هیچ Command Handler ثبت نمی‌شود و هیچ مسیر تغییر وضعیت از ورودی شبکه وجود ندارد. مقدار جاری با Timer/TimeProvider بر اساس `--interval-ms` به‌صورت Deterministic تغییر می‌کند (Digital toggle، Analog = initial + (tick%4)×1.0) و با COT=Spontaneous و CP56Time2a فقط به اتصال فعال ارسال می‌شود. ارسال‌ها با یک قفل ارسال (جدا از قفل وضعیت) سریال می‌شوند، اتصال فعال پیش از پاسخ GI ثبت می‌شود و اگر مقدار حین پاسخ GI تغییر کند، آخرین مقدار بلافاصله به‌صورت Spontaneous ارسال می‌شود. هر `Start` یک نمونه تازه `Server` می‌سازد (کتابخانه امکان Restart نمونه قبلی را ندارد).
- **رفتار خودکار کتابخانه:** `lib60870 2.3.0` پیش از صدا زدن Callbackهای ما چند نوع Frame را خودش پاسخ می‌دهد: برای COT غیرمنتظره روی TypeIDهای 100..103/105 پاسخ منفی `UNKNOWN_CAUSE_OF_TRANSMISSION` و برای `C_TS_TA_1` (TypeID 107) با COT غیر از ACTIVATION یک Echo مثبت `ACTIVATION_CON` (بدون تغییر وضعیت پردازش). این پاسخ‌ها از کد ما عبور نمی‌کنند، وضعیت Signal یا Process را تغییر نمی‌دهند و در بخش ۱۲ ثبت شده‌اند؛ همه ASDUهای دیگر (از جمله همه فرمان‌های 45..64) به `ASDUHandler` می‌رسند و بدون هیچ پاسخی رد می‌شوند.

## ۶. State Machine و AcquisitionRunner

وضعیت‌ها: `Disconnected → Connecting → Connected → Reconnecting → Failed | Stopped`؛ رویداد `StateChanged` در هر گذار Log و در Console به‌صورت `STATE` چاپ می‌شود.

| از | رویداد | به | اقدام |
|---|---|---|---|
| Disconnected | شروع Runner | Connecting | ConnectAsync با ConnectTimeout |
| Connecting | موفق (TCP+STARTDT) | Connected | GI با GiTimeout؛ اجرای Keepalive T3 |
| Connecting | خطا/Timeout | Reconnecting | Backoff اگر Attempt < MaxRetries، وگرنه Failed |
| Connected | قطع اتصال/T3/خطای خواندن | Reconnecting | Attempt++، انتظار Backoff |
| Reconnecting | شروع تلاش | Connecting | تأخیر = min(BaseDelay × 2^(Attempt-1)، MaxDelay) |
| Connected | GI موفق/دریافت موفق | Connected | Attempt=0 (Reset شمارنده موفقیت) |
| هر حالت | Cancel/Shutdown | Stopped | DisconnectAsync با Timeout؛ خروج 0 |
| Reconnecting/Connecting | Attempt ≥ MaxRetries | Failed | خروج 2 |

- `AcquisitionRunner` در `Scada.Core` است و فقط به `ISignalClient`، `IPhase0Log` و `TimeProvider` وابسته است؛ Retry با CancellationToken و تأخیر قابل Cancel.
- همه انتظارها Timeout یا Cancellation دارند؛ هیچ Wait نامحدود وجود ندارد. Attemptهای Log شامل شماره تلاش، تأخیر، علت خطا و وضعیت نهایی است.
- موفقیت اتصال+GI شمارنده را صفر می‌کند؛ GI ناموفق مانند قطع اتصال موجب Backoff می‌شود.

## ۷. Timeoutها و Shutdown

- **Connect/STARTDT:** `ConnectTimeout` برای TCP و `StartDtTimeout` جداگانه (پیش‌فرض ۳ ثانیه)؛ در صورت پایان، بستن اتصال و خطای Timeout.
- **GI:** `GiTimeout` برای دریافت ACT_CON/ACT_TERM و Sampleهای GI؛ پس از آن GI ناموفق.
- **T3 Keepalive:** Test Frame دوره‌ای مطابق `T3KeepAlive` (پیش‌فرض ۲۰ ثانیه) و T1 متناظر محدود (حداکثر ۲×T3)؛ Receive Timeout هیچ‌گاه نامحدود نیست.
- **Graceful Shutdown:** Cancel سیگنال (Ctrl+C یا `--run-for-ms`) → توقف Timerها → بستن اتصال با سقف ثابت ۲ ثانیه (`DisconnectTimeout`) و در صورت نیاز `Cancel()` + انتظار حداکثر ۱ ثانیه (`ConnectAbortTimeout`) → Dispose (انتظار حداکثر ۲+۱ ثانیه برای Consumer) → وضعیت `Stopped` → خروج 0. `AcquisitionRunner` هر مرحله Cleanup را حداکثر ۵ ثانیه منتظر می‌ماند. Simulator نیز Server را متوقف می‌کند و خروج 0 دارد (توقف `Server.Stop()` کتابخانه Timeout جداگانه ندارد؛ ریسک در بخش ۱۲ آمده است).

## ۸. CLI، خروجی Console و Exit Codes

- **Simulator:** `--port` (پیش‌فرض 2404)، `--bind` (پیش‌فرض `127.0.0.1`)، `--type digital|analog`، `--interval-ms`، `--initial`، `--quality` (نام/عدد Flag)، `--drop-after-ms`، `--restore-after-ms`، `--run-for-ms`. `--drop-after-ms` اتصال(های) فعال را می‌بندد و تا `--restore-after-ms` اتصال جدید نمی‌پذیرد؛ سپس Listening را از سر می‌گیرد.
- **Client:** فقط `--config <path>` (اجباری) به‌همراه `--connect-timeout-ms`، `--gi-timeout-ms`، `--max-retries`، `--retry-base-delay-ms`، `--retry-max-delay-ms`، `--run-for-ms` (نامشخص = تا Ctrl+C) و `--help`. گزینه‌های `--host`، `--port`، `--type`، `--ca` و `--ioa` حذف شده‌اند و با Exit 64 رد می‌شوند؛ آدرس/نوع Signalها فقط از Config کلاینت خوانده می‌شود (`ADR-0004`).
- **Arg parsing:** نام ناشناس، مقدار مفقود، عدد غیرمعتبر یا Timeout غیرمثبت → پیام Usage روی `stderr` و Exit **64**؛ هر خطای Runtime → Exit 1 (به‌جز موارد زیر).
- **Exit Codes:** Client: `0` پایان تمیز/Stopped، `2` اتمام MaxRetries (Failed)، `64` آرگومان نامعتبر. Simulator: `0` پایان تمیز، `1` خطای Runtime، `64` آرگومان نامعتبر.
- **Console stdout (قطعی):** فقط دو قالب زیر با `InvariantCulture`، UTC با فرمت `yyyy-MM-ddTHH:mm:ss.fffZ`، ترتیب فیلدها ثابت (قرارداد جدید کلاینت Config-Driven طبق `ADR-0004`؛ `ConsoleFormatter.FormatSample`/`FormatState` قدیمی برای سازگاری حفظ شده‌اند):
  - `SAMPLE|endpoint_id=...|signal_id=...|display_name=...|type=Digital|common_address=1|information_object_address=1001|value=True|quality=Good|src=...Z|recv=...Z|state=Connected|reason=Initial`
  - `STATE|endpoint_id=...|state=Connecting|attempt=1|reason=connecting`
- Quality چند Flag با `,` یا نام `Good`؛ Sample فقط با CP56Time2a معتبر (پرچم IV صفر، فیلدهای تاریخ/ساعت معتبر، سال 2000..2127) پذیرفته می‌شود؛ ASDU با Timestamp ناموجود/نامعتبر یا مقدار Analog غیرمتناهی (NaN/±Infinity) به‌جای ساخت Sample جعلی با Log `asdu_rejected` رد می‌شود. مقدار Analog باید در محدوده Short Float (TypeID 36) قابل نمایش باشد؛ در غیر این صورت CLI با Exit 64 و `SetSignal`/Mapper با `ArgumentException` رد می‌کنند.

## ۹. Failure Matrix

| سناریو | تشخیص | رفتار | نتیجه |
|---|---|---|---|
| اتصال refuse/Timeout | ConnectAsync | Log، Backoff، تلاش مجدد تا MaxRetries | Failed → Exit 2 |
| STARTDT تأیید نشود | StartDtTimeout | بستن اتصال، Backoff | مانند بالا |
| GI بی‌پاسخ/ناقص | GiTimeout یا نبود TERM | Log، Backoff | مانند بالا |
| قطع پس از اتصال | WaitForDisconnectAsync/Receive Timeout | Reconnecting، Attempt++ | Reconnect یا Failed |
| T3 بدون پاسخ | T1/Keepalive Timeout | قطع و Reconnect | مطابق بالا |
| ASDU malformed/TypeID نامعتبر | TryDecode/Exception مرزی | Log+Drop آن ASDU؛ اتصال حفظ یا Reconnect | بدون Crash |
| Quality نامعتبر/NotTopical | Bitmap Quality | Sample با Quality مربوطه چاپ می‌شود | بدون Crash |
| CA/IOA غیرمنتظره | Mapper | Log+Drop | Sample جعلی تولید نمی‌شود |
| فرمان ورودی به Simulator | Handler رد | Log+Drop، بدون تأیید/تغییر | بدون Command واقعی |
| Shutdown/Cancel | CancellationToken | STOPDT/Close محدود | Stopped → Exit 0 |
| آرگومان نامعتبر | Parser | Usage روی stderr | Exit 64 |
| پرشدن صف Sample | MaxQueuedSamples | Drop + Log `sample_dropped` برای هر Sample (شمارنده تجمعی پیاده‌سازی نشد) | بدون OOM |

## ۱۰. وابستگی‌ها

| پروژه | Dependency | دلیل |
|---|---|---|
| `Scada.Core` | فقط BCL (`net10.0`) | استقلال از کتابخانه پروتکل و قابلیت جایگزینی Stack |
| `Scada.Protocol.Iec104` | `lib60870.NET 2.3.0` (GPL-3.0-only) | پیاده‌سازی استاندارد IEC104 Client/Server؛ Transitive: `System.IO.Ports 6.0.0` |
| `Scada.RtuSimulator`, `Scada.ConsoleClient` | پروژه‌های داخلی | بدون NuGet اضافه |
| تست‌ها | `xunit` + `Microsoft.NET.Test.Sdk` (فقط پروژه‌های تست) | چارچوب تست استاندارد .NET؛ بدون ورود به خروجی محصول؛ دلیل افزودن Dependency جدید |
| لاگ/زمان | `IPhase0Log` و `System.TimeProvider` داخلی | جلوگیری از Dependency اضافه (Serilog/Logging) در فاز صفر |

قفل نسخه‌ها با `packages.lock.json` و `RestorePackagesWithLockFile` پیشنهاد می‌شود؛ هیچ PackageReference به `Scada.Core` اضافه نمی‌شود.

## ۱۱. طرح تست

- **Unit (`Scada.Protocol.Iec104.Tests`):** Mapper برای TypeID 30/36 (Decode/Encode، Quality bits، CP56Time2a UTC، COT mapping)؛ فیلتر CA/IOA؛ ASDU ناقص/نامعتبر/TypeID ناشناس → Drop بدون Exception؛ Validator گزینه‌ها؛ Runner با FakeTimeProvider/ISignalClient جعلی (Backoff نمایی، Reset شمارنده، MaxRetries→Failed، Cancel→Stopped)؛ Formatter (InvariantCulture، UTC، ترتیب فیلدها)؛ Parser آرگومان‌ها (Exit 64).
- **Integration درون‌Process (`Scada.Phase0.IntegrationTests`):** Server+Client واقعی روی پورت آزاد (TcpListener روی پورت 0 برای انتخاب پورت): مقدار اولیه Digital/Analog، تغییر مقدار بدون Restart، GI، Quality Invalid، قطع/بازیابی اتصال و Reconnect موفق، توقف Server، Shutdown تمیز.
- **Two-Process:** اجرای DLLهای Buildشده (`dotnet exec` یا مستقیم) با `ProcessStartInfo`، WorkingDirectory = پوشه موقت خالی، پورت آزاد؛ assert خروجی SAMPLE/STATE و Exit Codeها (0/2/64) و نبود Deadlock/Timeout با `WaitForExitAsync` محدود.
- **Fake Server خام TCP:** شنود پورت، تکمیل Handshake TESTFR/STARTDT و GI حداقلی؛ ثبت تمام Frameهای Client و assert نبودن هیچ TypeID فرمان (45، 46، 47، 48، 49، 50 و …)؛ ارسال بایت‌های Malformed/بریده/ASDU نامعتبر → Client نباید Crash کند و باید Log/Reconnect/RST داشته باشد.
- **پاکیزگی فایل‌سیستم:** پس از اجرای دو Process در Temp خالی، هیچ فایل Database/Historical/Log روی دیسک ایجاد نشود (Directory خالی بماند؛ فقط stderr/stdout).
- **Verification:** `dotnet restore`، `dotnet build --configuration Release --no-restore`، `dotnet test --configuration Release --no-build` (طبق `AGENTS.md`) و در صورت وجود Analyzer/Format، اجرای همان‌ها.

## ۱۲. ریسک‌های امنیتی و کاهش آن‌ها

- **GPL-3.0:** توزیع محصول بدون تصمیم مجوز ممنوع؛ License Gate در `ADR-0002` ثبت شده و باید قبل از Release بررسی شود (اجبار CI برای آن وجود ندارد).
- **عدم احراز هویت/TLS در IEC104:** پروتکل احراز هویت ندارد و فاز صفر TLS ندارد؛ Simulator به‌صورت پیش‌فرض فقط `127.0.0.1` Bind می‌شود، در صورت Bind غیر Loopback هشدار `non_loopback_bind` در stderr ثبت می‌شود و هر دو `--help` و `src/README.md` نبود TLS/احراز هویت را به کاربر هشدار می‌دهند. هر Sample دریافتی در Client بدون احراز هویت است؛ استفاده فقط در شبکه Lab ایزوله مجاز است.
- **Command Injection/Write:** هیچ API عمومی Command در Adapter نیست؛ Server هیچ Command Handler ثبت نمی‌کند؛ GI فقط با `C_IC_NA_1`، COT=ACTIVATION، Test=false، CA/QOI معتبر پذیرفته می‌شود و DEACTIVATION/TypeID 105/سایر ASDUها رد می‌شوند. **محدودیت کتابخانه:** `lib60870 2.3.0` برای COT غیرمنتظره روی TypeIDهای 100..103/105 خودش پاسخ منفی `UNKNOWN_CAUSE_OF_TRANSMISSION` و برای `C_TS_TA_1` (107) با COT غیر از ACTIVATION یک Echo مثبت `ACTIVATION_CON` می‌فرستد؛ این پاسخ‌ها هیچ اثری روی Process/Signal ندارند و از Callbackهای ما عبور نمی‌کنند. تست‌های Raw TCP عدم ارسال Command از Client و رد بدون Echo/Positive-Confirmation برای TypeID 45 و 105 و DEACTIVATION را اثبات می‌کنند.
- **DoS/Resource:** صف Sample محدود (`MaxQueuedSamples`)، صف ارسال کتابخانه محدود (16)، تاریخچه TypeIDهای ردشده محدود به ۶۴ مورد، Log ردها throttle می‌شود (۲۰ مورد اول و سپس هر ۱۰۰ مورد؛ با فیلد `rejected_total`)، همه I/Oهای Client Timeout دارند، MaxRetries محدود است و بدنه خام Log نمی‌شود. **محدودیت‌های شناخته‌شده فاز صفر:** Simulator فقط یک اتصال هم‌زمان می‌پذیرد و Watchdog برای STARTDT/Idle ندارد؛ یک Peer ساکت می‌تواند Slot را تا بسته‌شدن سوکت اشغال کند. `Server.Stop()` کتابخانه Timeout داخلی ندارد و `Connection.Close()` در مسیرهای ما با Task محدود و `Cancel()` مهار شده است. Reset شدن شمارنده Retry پس از هر اتصال+GI موفق یعنی Peer ناپایدار می‌تواند بدون پایان Retry نوسان کند (تأخیر Backoff و Logها محدود و قابل مشاهده‌اند).
- **Log Injection/Output Injection:** پاک‌سازی CR/LF، کاراکترهای کنترلی (از جمله ESC) و `|` در `ConsoleFormatter` و `TextWriterPhase0Log`؛ خطاهای CLI مقدار خام ورودی را روی stderr محلی بازتاب می‌دهند (ریسک فقط Terminal محلی).
- **Supply Chain:** فقط نسخه ثابت 2.3.0 از NuGet رسمی؛ `packages.lock.json` و `RestorePackagesWithLockFile` برای پروژه‌های `src` فعال است (پروژه‌های تست Lock ندارند و Restore با `--locked-mode` اجرا نمی‌شود)؛ وابستگی Transitive `System.IO.Ports 6.0.0` بدون استفاده واقعی در فاز صفر وارد می‌شود؛ عدم کپی کد GPL.
- **Referential/Secrets:** هیچ Secret، DB یا داده تاریخی ذخیره نمی‌شود؛ داده فقط در حافظه و stdout/ephemeral است.

## ۱۳. ترتیب پیاده‌سازی (وظایف)

1. ساخت `src/Scada.Phase0.sln` و ۶ پروژه با TFM `net10.0`، ارجاعات و `lib60870.NET 2.3.0` فقط در `Scada.Protocol.Iec104`؛ افزودن Lock و تنظیم Build.
2. پیاده‌سازی `Scada.Core`: قراردادها (`SignalId`…`Iec104ConnectionOptions`، `IPhase0Log`، Validator)، Formatter، Parser و Runner + تست‌های Unit.
3. پیاده‌سازی `Iec104AsduMapper` و تست‌های Decode/Encode/Malformed/Filter.
4. پیاده‌سازی `Iec104SignalServer` و `Scada.RtuSimulator` (CLI کامل، سناریوی deterministic، drop/restore) + تست‌های Server.
5. پیاده‌سازی `Iec104ClientAdapter` (Timeoutها، STARTDT/GI، T3، رویدادها، صف) و تست‌های Adapter.
6. پیاده‌سازی `Scada.ConsoleClient` و اتصال Runner/Formatter/CLI؛ تست Exit Codes.
7. تست‌های Integration درون‌Process، Fake TCP، Two-Process و پاکیزگی Temp.
8. اجرای `dotnet restore/build/test` در Release، بازبینی Security/Scope، گزارش فایل‌های تغییریافته.

## ۱۴. خارج از محدوده (Out of Scope)

UI/SLD، ASP.NET Core API، WebSocket عمومی، Database/Historian/هر فایل تاریخی، Alarm/Event Engine، RBAC/Authentication، Multi-Site/Multi-Device، DNP3/IEC101/OPC UA/TASE.2، Object Designer، محاسبه Energized/De-energized، هر نوع Command/Write، HA/Replication، Docker/Container و هر قابلیت خارج از `phase-0-iec104-console.md`.

## ۱۵. سؤالات باز (پاسخ‌داده‌شده در پیاده‌سازی)

1. پیش‌فرض‌ها: Client `ConnectTimeout=StartDtTimeout=GiTimeout=3000ms` (CLI: `--connect-timeout-ms` مشترک TCP/STARTDT و `--gi-timeout-ms`)، `T3=20s`، `MaxRetries=3`، `Base=500ms`، `MaxDelay=5000ms`، `MaxQueuedSamples=100`؛ Simulator `interval=1000ms`، `bind=127.0.0.1`، `port=2404`.
2. بدون `--run-for-ms` هر دو Process تا Ctrl+C اجرا و با Exit Code 0 متوقف می‌شوند.
3. GI ناموفق مانند خطای اتصال: بستن اتصال، Backoff و اتصال مجدد (Attempt افزایش می‌یابد).
4. Simulator فقط یک Client هم‌زمان (`MaxOpenConnections=1`، `SINGLE_REDUNDANCY_GROUP`، `REMOVE_OLDEST`)؛ رفتار دقیق اتصال دوم کتابخانه در فاز صفر آزموده/تضمین نشده و Client دوم پشتیبانی نمی‌شود.
5. چارچوب تست `xUnit` + `Microsoft.NET.Test.Sdk`؛ SDK با `global.json` روی `10.0.404` (`rollForward: latestPatch`) قفل شده و TFM همه پروژه‌ها `net10.0` است.
6. کد cross-platform نوشته شده ولی Verification فقط روی Windows انجام شده است.
7. قالب SAMPLE/STATE در بخش ۸ و `ConsoleFormatter` نهایی شده؛ Quality به‌صورت نام Flagهای ترکیب‌شده با `,` (مثلاً `Invalid,NotTopical`) و Timestamp همیشه UTC با میلی‌ثانیه است.

## ۱۶. وضعیت پیاده‌سازی و انحرافات نسبت به طرح

- **Solution:** `src/Scada.Phase0.sln` شامل ۶ پروژه (`Scada.Core`، `Scada.Protocol.Iec104`، `Scada.RtuSimulator`، `Scada.ConsoleClient`، `Scada.Protocol.Iec104.Tests`، `Scada.Phase0.IntegrationTests`)؛ `global.json` در ریشه مخزن؛ `TreatWarningsAsErrors=true` و `RestorePackagesWithLockFile=true` در پروژه‌های `src`.
- **قراردادهای Core:** `Iec104ConnectionOptions` یک Record با اعتبارسنجی `Validate()` است (نه سازنده Positional)؛ `SignalId` فقط IPv4 می‌پذیرد؟ خیر، Host در `Validate()` فقط IPv4 معتبر (بدون نام میزبان) می‌پذیرد؛ `IOA` در CLI تا 65535 محدود است ولی Validator/Mapper تا `0xFFFFFF` را می‌پذیرند. `SignalSample` و سایر Recordها مطابق طرح هستند.
- **Server:** به‌دلیل رفتار کتابخانه 2.3.0 (رویداد `ACTIVE` برای اولین STARTDT صادر نمی‌شود)، اتصال فعال در `InterrogationHandler` ثبت می‌شود و ارسال Spontaneous با `connection.SendASDU` مستقیم انجام می‌شود (نه `Server.EnqueueASDU`). هر `Start` نمونه تازه `Server` می‌سازد. `ReceivedInboundTypeIds` تاریخچه محدود ۶۴تایی است. اعتبارسنجی GI شامل TypeID/COT/Test/Negative/CA/QOI است.
- **Client Adapter:** `MaxQueuedSamples` با `Channel<SignalSample>` محدود (`FullMode=Wait` + `TryWrite` → Drop با Log `sample_dropped`)؛ `Autostart=false` و STARTDT دستی؛ `Close()` کتابخانه در همه مسیرها با Task محدود (۲ ثانیه) و `Cancel()` (۱ ثانیه) مهار می‌شود؛ خطاهای غیر Timeout اتصال با Exception اصلی منتقل می‌شوند تا `connection_failed` از `timeout` قابل تفکیک باشد؛ GI هم‌زمان رد می‌شود، `ACT_TERM` منفی GI را Fail می‌کند و ACT_CON/ACT_TERM با Test flag نادیده گرفته می‌شود.
- **CLI و Output:** Host/Bind فقط IPv4؛ `--run-for-ms` و `--help` مطابق طرح؛ `--quality` علاوه بر نام/عدد، Flagهای ترکیبی با `,` یا `+` را می‌پذیرد؛ Client برای ایزوله‌کردن نوشته‌های تشخیصی کتابخانه روی stdout، `Console.SetOut(TextWriter.Null)` را پس از گرفتن مرجع stdout اصلی تنظیم می‌کند و SAMPLE/STATE را با قفل روی همان مرجع می‌نویسد.
- **Simulator:** الگوی مقدار Analog `initial + (tick % 4) × 1.0` است (Digital: `tick%2==1 ? !initial : initial`)؛ در طول Outage نیز مقدار جاری به‌روزرسانی می‌شود ولی ارسالی انجام نمی‌شود.
- **تست‌ها:** `Scada.Protocol.Iec104.Tests` شامل ۲۰۹ تست و `Scada.Phase0.IntegrationTests` شامل ۴۰ تست (مجموع ۲۴۹) در Debug و Release سبز هستند (مجموعه Integration در Release دو بار پشت سر هم اجرا و هر دو بار سبز شد). زمان‌بندی تست‌های Two-Process با حاشیه بازتر تنظیم شد تا زیر بار اجرای موازی پایدار بماند (مثلاً Outage در ۳ ثانیه پس از شروع Simulator). یک باگ واقعی در Mapper هنگام ASDU با تعداد Element بیشتر از Payload کشف و رفع شد (اعتبارسنجی همه Elementهای اعلام‌شده پیش از پذیرش) و تست‌های امنیتی/مرزی برای GI نامعتبر، TypeID 105، بارگذاری بیش از حد (Flood با ۱۲۰ فریم و بررسی محدودبودن تاریخچه/Log)، Negative GI Termination و محدوده Short Float اضافه شدند.
- **مستندسازی:** `src/README.md` دستورات Build/Run/Test و محدودیت‌های امنیتی فاز صفر را شرح می‌دهد؛ `ADR-0002` بدون تغییر تصمیم مجوز باقی مانده است.
