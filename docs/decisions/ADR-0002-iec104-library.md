# ADR-0002: انتخاب کتابخانه IEC 60870-5-104 برای فاز صفر

- وضعیت: پذیرفته‌شده برای فاز صفر، مشروط به رفع تکلیف مجوز قبل از توزیع محصول
- تاریخ: ۲۰۲۶-۱۲-۲۶
- مرتبط: `ADR-0001`، `docs/plans/phase-0-iec104-console.md`، `docs/plans/phase-0-architecture.md`

## تصمیم

برای فاز صفر، بسته NuGet زیر فقط در پروژه `Scada.Protocol.Iec104` استفاده می‌شود:

```text
Package: lib60870.NET
Version: 2.3.0 (published 2025-03-25)
License: GPL-3.0-only (با امکان دریافت مجوز تجاری از MZ Automation GmbH)
Author: Michael Zillgith / MZ Automation GmbH
Target: netstandard2.0 (سازگار با net10.0)
Dependencies: System.IO.Ports 6.0.0
```

نقش‌ها:

- `Scada.RtuSimulator` با کلاس `Server` کتابخانه، نقش IEC 104 Server/Outstation را اجرا می‌کند.
- `Scada.ConsoleClient` از طریق Adapter داخلی و کلاس `Connection` کتابخانه، نقش IEC 104 Client/Master را اجرا می‌کند.
- `Scada.Core` هیچ ارجاعی به `lib60870.NET` ندارد. تمام انواع کتابخانه در مرز `Scada.Protocol.Iec104` به قرارداد داخلی Signal ترجمه می‌شوند.

## تکلیف مجوز (License Gate)

`lib60870.NET` تحت **GPL-3.0-only** منتشر شده است. استفاده داخلی و ارزیابی فاز صفر مشکلی ایجاد نمی‌کند، اما توزیع محصول (Binary یا SaaS) بدون یکی از دو شرط زیر مجاز نیست:

1. دریافت مجوز تجاری از MZ Automation GmbH؛ یا
2. انتشار کل محصول مطابق GPL-3.0.

این تکلیف باید قبل از اولین توزیع/انتشار محصول تصمیم‌گیری و در یک ADR جدید ثبت شود. اگر هیچ‌کدام از دو مسیر پذیرفته نشود، Adapter باید با یک Stack دارای مجوز سازگار (تجاری یا In-house) جایگزین شود؛ قرارداد داخلی Signal، Connection Manager و تست‌ها نباید تغییر کنند.

در فاز صفر هیچ کد GPL کتابخانه کپی یا ویرایش نمی‌شود و فقط از بسته NuGet رسمی استفاده می‌شود.

## مقایسه گزینه‌ها

معیارها بر اساس نیاز فاز صفر: Client و Server، TypeIDهای مورد نیاز (`M_SP_TB_1=30`، `M_ME_TF_1=36`، `C_IC_NA_1=100`)، Quality و CP56Time2a، Spontaneous، Cyclic، General Interrogation، Timeout/Reconnect، تست‌پذیری، License، نگهداری، مستندات، امکان Simulator، جلوگیری از Command، و سازگاری Windows/Linux. اطلاعات از nuget.org، nuspec و مخازن رسمی در تاریخ ۲۰۲۶-۱۲-۲۶ بررسی شد.

| گزینه | Client/Server | TypeID و Quality/Timestamp | Spontaneous / Cyclic / GI | Timeout و Reconnect | تست‌پذیری و مستندات | License | نگهداری | Simulator و جلوگیری از Command | Windows/Linux | نتیجه |
|---|---|---|---|---|---|---|---|---|---|---|
| **lib60870.NET 2.3.0** | هر دو (`Connection`، `Server`) | `M_SP_TB_1`، `M_ME_TF_1`، `QualityDescriptor`، `CP56Time2a` | Spontaneous با `EnqueueASDU`؛ Cyclic با COT=PERIODIC؛ GI با `InterrogationHandler` و `SendACT_CON/TERM` | T0..T3، k/w، `SetConnectTimeout`، `ReceiveTimeout`؛ Reconnect باید در لایه ما پیاده شود | API روشن، مثال‌های رسمی، ۸۷ هزار دانلود، قابل تست با Test Double | GPL-3.0-only یا تجاری | فعال؛ نسخه 2.3.0 در مارس 2025، مخزن ۱۷۱ ستاره | Server کامل برای Simulator؛ Command فقط اگر برنامه صدا بزند؛ Adapter هیچ متد Command ارائه نمی‌دهد | netstandard2.0؛ تست‌شده روی Windows/Linux | **انتخاب‌شده (با License Gate)** |
| LFDCC.IEC60870.CS104 8.0.2 | هر دو، Async | هر دو TypeID و CP56Time2a | GI و Spontaneous طبق README | Timeoutهای داخلی و async | مستندات XML خوب، اما مخزن از ژوئیه ۲۰۲۶ و ۱ ستاره | ادعای MIT | بسیار جدید و پرتغییر (۴.۰ تا ۸.۰ در ۵ ماه) | Server دارد؛ Command در API هست | net6.0 + TouchSocket | **رد** |
| iec60870_5_104 21.6.18 (FreyrSCADA) | هر دو | پوشش کامل ASDU | GI، Cyclic، Spontaneous | داخلی C | Wrapper نازک روی DLL بومی؛ مستندات تجاری | تجاری، توزیع مجدد ممنوع، نیاز به خرید | فعال تجاری | Server دارد؛ Command دارد | فقط x64 ویندوز/لینوکس با DLL بومی | **رد** |
| IEC60870 1.2.0 (minhdtb) | عمدتاً محدود/قدیمی | پوشش ناقص | GI پایه | محدود | قدیمی، بدون تست مشخص | GPL-3.0 (مخزن آرشیو شده) | متوقف از ۲۰۱۹ | مناسب Simulator نیست | `net45` فقط | **رد** |
| Zeus.Protocols.Iec104 0.20.1 | Client کامل؛ Server به‌صورت Responder درون Host |SinglePoint/Normalized/Scaled/ShortFloat | GI و Responder | T1..T3 | وابسته به چند بسته Zeus، نسخه pre-1.0، مستندات عمدتاً غیرانگلیسی | MIT | فعال اما بسیار جوان | نیازمند کل Host/DI؛ Command در API | net8.0 | **رد** |
| Vinci.Protocols.Iec60875_104 1.2022.926.50 | نامشخص | نامشخص | نامشخص | نامشخص | بدون مستندات و بدون مخزن | **بدون مجوز** | متوقف از ۲۰۲۲ | نامشخص | نامشخص | **رد** |
| Electrical.SCADA 1.4.0 | IEC104 در کنار Modbus/DNP3 | پوشش گسترده | همراه Historian/Alarm/Tag DB | دارد | بسته‌های اضافی خارج از محدوده؛ سابقه کم | MIT | جدید (۲۰۲۶) | کل چارچوب SCADA را تحمیل می‌کند (Scope Creep) | net8.0+ | **رد** |
| پیاده‌سازی In-house کدک حداقلی | فقط زیرمجموعه Read-only | فقط TypeIDهای فاز صفر | GI و Spontaneous ساده | کامل در کنترل ما | نیازمند تست Wire-level و ریسک Interoperability | مالکیت پروژه | تحت کنترل ما | Simulator می‌شود؛ Command اصلاً پیاده نمی‌شود | هر دو | **گزینه پشتیبان** در صورت رد GPL |

### چرا LFDCC با وجود ادعای MIT رد شد؟

README رسمی مخزن `LFDCC/IEC60870` صراحتاً می‌گوید پروژه از `lib60870.NET` (GPLv3) مشتق شده و «اعلان‌های کپی‌رایت اصلی از سورس حذف شده‌اند» و سپس با مجوز MIT منتشر شده است. حذف اعلان GPL و تغییر مجوز یک اثر مشتق، ریسک حقوقی جدی ایجاد می‌کند؛ بنابراین حتی با API جذاب‌تر، برای پروژه صنعتی قابل اتکا نیست.

### چرا FreyrSCADA رد شد؟

بسته فقط یک Wrapper روی کتابخانه بومی بسته (`iec104x64d.dll` / `.so`) است، مجوز آن استفاده تک‌کاربره و ممنوعیت توزیع مجدد را تحمیل می‌کند و بدون خرید مجوز تجاری قابل استفاده در محصول نیست. همچنین وابستگی بومی، تست و استقرار روی Targetهای غیر x64 را پیچیده می‌کند.

## TypeIDها و جلوگیری از Command

در فاز صفر فقط این TypeIDها در مسیر داده استفاده می‌شوند:

| TypeID | عدد | کاربرد |
|---|---:|---|
| `M_SP_TB_1` | 30 | وضعیت دیجیتال با Quality و CP56Time2a |
| `M_ME_TF_1` | 36 | مقدار آنالوگ Float کوتاه با Quality و CP56Time2a |
| `C_IC_NA_1` | 100 | General Interrogation (فقط Activation/Confirmation/Termination) |

TypeIDهای Command (مانند `C_SC_NA_1=45`، `C_DC_NA_1=46`، `C_SE_NA_1=48`، `C_SE_NB_1=49`، `C_SE_NC_1=50`، `C_RC_NA_1=47` و فرمان‌های پارامتری) هرگز توسط Client ارسال نمی‌شوند:

- `Iec104ClientAdapter` هیچ متد عمومی Write/Command/Setpoint در اختیار مصرف‌کننده قرار نمی‌دهد؛ تنها عملیات‌های Connection، STARTDT/STOPDT، General Interrogation و Test/Keepalive مجازند.
- `Scada.RtuSimulator` هیچ Handler فرمانی ثبت نمی‌کند، فقط `InterrogationHandler` دارد و ASDUهای ورودی غیر از GI را فقط ثبت می‌کند و بدون تغییر مقدار می‌پذیرد/رد می‌کند. پاسخ‌های خودکار کتابخانه برای بعضی COTهای غیرمنتظره (از جمله انواع 100–103/105 و `C_TS_TA_1=107`) در کد ما قابل حذف نیستند و در `docs/plans/phase-0-architecture.md` مستند شده‌اند؛ هیچ‌کدام وضعیت پردازش یا مقدار Signal را تغییر نمی‌دهند.
- تست Integration با Server خام TCP بررسی می‌کند که هیچ ASDU با TypeID فرمان از Client ارسال نشود.

## پیامدها

- یک وابستگی NuGet جدید (به‌همراه `System.IO.Ports 6.0.0` به‌صورت Transitive) فقط در `Scada.Protocol.Iec104` اضافه می‌شود.
- Protocol Adapter کوچک و نازک می‌ماند و از `Scada.Core` جدا است.
- تکلیف مجوز GPL قبل از توزیع باید در برنامه پروژه پیگیری شود.
- در صورت نیاز به جایگزینی کتابخانه، فقط `Scada.Protocol.Iec104` تغییر می‌کند.
