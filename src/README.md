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
  Scada.Core/                    قراردادهای Signal، Runner، فرمت خروجی (بدون وابستگی پروتکل)
  Scada.Protocol.Iec104/         Adapterهای Server و Client روی lib60870.NET
  Scada.RtuSimulator/            اجرایی IEC 104 Server (Outstation)
  Scada.ConsoleClient/           اجرایی IEC 104 Client/Master فقط‌خواندنی
tests/
  Scada.Protocol.Iec104.Tests/       تست‌های واحد Core، Mapper، Adapterها و Runner
  Scada.Phase0.IntegrationTests/     تست‌های Integration با TCP خام و اجرای دو پروسه
docs/
  decisions/ADR-0002-iec104-library.md
  plans/phase-0-architecture.md
```

وابستگی NuGet فقط در `Scada.Protocol.Iec104` است. `Scada.Core` هیچ ارجاعی به `lib60870.NET` یا هر اسمبلی حاوی `60870` ندارد (با تست هم بررسی می‌شود).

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

Simulator (Digital، پیش‌فرض روی 127.0.0.1:2404):

```powershell
dotnet src\Scada.RtuSimulator\bin\Release\net10.0\Scada.RtuSimulator.dll --type digital --interval-ms 1000 --run-for-ms 10000
```

Client (فقط‌خواندنی):

```powershell
dotnet src\Scada.ConsoleClient\bin\Release\net10.0\Scada.ConsoleClient.dll --type digital --run-for-ms 5000
```

نمونه Analog با Quality غیر Good و قطع/وصل عمدی:

```powershell
dotnet src\Scada.RtuSimulator\bin\Release\net10.0\Scada.RtuSimulator.dll --type analog --initial 12.5 --quality invalid --drop-after-ms 3000 --restore-after-ms 3500 --run-for-ms 9000
dotnet src\Scada.ConsoleClient\bin\Release\net10.0\Scada.ConsoleClient.dll --type analog --run-for-ms 5000
```

گزینه‌ها و پیش‌فرض‌ها با `--help` در هر دو اجرایی نمایش داده می‌شوند.

## قرارداد خروجی Client

- `stdout` فقط شامل خطوط ماشین‌خوان `SAMPLE|...` و `STATE|...` است؛ همه Logها به `stderr` می‌روند. خروجی کتابخانه که ممکن است روی `Console.Out` بنویسد ایزوله شده است.
- نمونه خط Sample:

```text
SAMPLE|rtu=RTU-001|point=FEEDER-01.BREAKER.STATUS|type=Digital|value=True|quality=Good|src=2026-12-26T10:00:00.000Z|recv=2026-12-26T10:00:00.120Z|state=Connected|reason=Initial
```

- نمونه خط State:

```text
STATE|state=Connected|attempt=0|reason=Initial
```

- کاراکترهای کنترلی و جداکننده `|` در فیلدهای متنی Sanitize می‌شوند تا هر رکورد در یک خط باقی بماند.
- کدهای خروج Client: `0` توقف تمیز، `2` اتمام Retryها، `1` خطای Runtime، `64` آرگومان نامعتبر.
- کدهای خروج Simulator: `0` توقف تمیز، `1` خطای Runtime، `64` آرگومان نامعتبر.

## محدودیت‌ها و نکات امنیتی فاز صفر

- **بدون TLS و بدون Authentication**: هر دو طرف فقط برای Loopback یا شبکه آزمایشی ایزوله مناسب‌اند. Bind پیش‌فرض `127.0.0.1` است و Bind غیر Loopback هشدار `non_loopback_bind` ثبت می‌کند.
- **فقط IPv4** و **فقط یک Client هم‌زمان** (`MaxOpenConnections=1`)؛ Client اضافی رد می‌شود.
- **بدون Watchdog بیکاری/STARTDT** روی اتصال باز؛ Client خودش T3 Keepalive می‌فرستد، اما Server اتصال ساکت را قطع نمی‌کند.
- **فقط دو نوع داده**: `M_SP_TB_1 (30)` و `M_ME_TF_1 (36)` و فقط General Interrogation (`C_IC_NA_1=100`). هیچ Command، Write یا Setpoint در API عمومی Adapterها وجود ندارد.
- **رفتار خودکار کتابخانه**: lib60870 برای بعضی ASDUهای غیرمنتظره پاسخ خودکار می‌دهد (مثلاً `UNKNOWN_CAUSE_OF_TRANSMISSION` منفی برای COT غیرمنتظره روی Typeهای 100–103/105 و `ACTIVATION_CON` مثبت برای `C_TS_TA_1=107`). این پاسخ‌ها حالت پردازش را تغییر نمی‌دهند، اما قابل حذف/تغییر در لایه ما نیستند و در `docs/plans/phase-0-architecture.md` ثبت شده‌اند.
- **Timeout اتصال/توقف کتابخانه**: توقف `Server` به‌صورت مستقل Timeout ندارد؛ بستن سمت Client با Timeout محدود انجام می‌شود.
- **بدون Idle Timeout اتصال‌های نیمه‌باز** و بدون احراز هویت فریم‌ها؛ امنیت به مرز شبکه واگذار شده است.
- **License Gate**: استفاده در فاز صفر داخلی/ارزیابی است؛ توزیع محصول نیازمند مجوز تجاری یا انتشار GPL-3.0 است (ADR-0002). هیچ CI برای اعمال این Gate وجود ندارد و باید در فرایند انتشار بررسی شود.
- تست‌ها فقط روی Windows اجرا شده‌اند و پروژه‌های تست Lock File ندارند.
