# AVEVA System Platform / InTouch

## Scope

این بررسی بر AVEVA System Platform و AVEVA InTouch HMI متمرکز است و قابلیت‌هایی را بررسی می‌کند که برای یک SCADA برق با ۵۰۰ سایت، ۵۰۰ دستگاه، حداکثر ۳۰۰٬۰۰۰ تگ و ۵۰ کاربر همزمان الگو می‌دهند. فاز اول موردنظر، دریافت داده از شبیه‌ساز RTU و ذخیره‌سازی آن است.

System Platform یک پلتفرم عملیاتی چندمنظوره است. AVEVA آن را برای SCADA، MES و IIoT معرفی می‌کند و معماری آن را object-based می‌داند. InTouch در این ترکیب عمدتاً لایه HMI/visualization و تعامل اپراتور است، نه یک EMS تخصصی یا یک DCS کامل. Historian یک جزء زمانی مستقل در اکوسیستم است و برای داده‌های فرایندی، alarm و event به کار می‌رود. بنابراین محصول ترکیبی SCADA/HMI + application/object platform + historian است؛ EMS برق به‌صورت محصول تخصصی جداگانه در این منابع اثبات نشده است. [1] [2] [3]

این گزارش تحقیق محصول است، نه طراحی نهایی سامانه. ظرفیت‌های عددی هدف پروژه در مستندات عمومی بررسی‌شده به‌صورت benchmark معتبر منتشر نشده‌اند.

## Verified Findings

### 1. جایگاه واقعی محصول

System Platform قابلیت‌های SCADA پیشرفته دارد، اما دامنه اعلام‌شده آن از SCADA فراتر می‌رود و MES و IIoT را هم پوشش می‌دهد. مدل محصول، دارایی‌های واقعی را با template و object بازنمایی می‌کند و داده، alarm و logic را در چارچوب مشترک نگه می‌دارد. [1]

InTouch HMI نرم‌افزار visualization برای دید بلادرنگ، کنترل و واکنش اپراتور به وضعیت فرایند است. صفحه محصول InTouch آن را HMI visualization می‌نامد؛ بنابراین InTouch را نباید با لایه جمع‌آوری تله‌متری یا Historian یکی دانست. [2]

AVEVA Historian برای time-series و alarm/event طراحی شده است. دیتاشیت System Platform می‌گوید Historian از block technology برای ثبت داده استفاده می‌کند و داده‌های دیررس و اختلاف ساعت سیستم‌ها را مدیریت می‌کند. این یک Historian صنعتی است، نه صرفاً جدول SQL عمومی. [3]

### 2. معماری استقرار و مقیاس‌پذیری

معماری از single-box به client/server و multi-tier قابل گسترش است. دیتاشیت رسمی می‌گوید اجزا می‌توانند روی چند سرور توزیع شوند و این کار برای uptime و redundancy انجام شود. معماری نمونه AVEVA شامل PLC/RTU/device، application serverهای redundant، application engineها، workstationها و Historian است. [3] [4]

صفحه محصول اضافه‌کردن application engine برای horizontal scaling را ذکر می‌کند. این الگو برای جداکردن دامنه‌های site/region یا بارهای ارتباطی و محاسباتی مفید است. [1]

پلتفرم on-premises، cloud و hybrid را پشتیبانی می‌کند. این گزاره درباره گزینه استقرار است و به‌تنهایی ظرفیت یا SLA مشخصی برای deployment ابری اثبات نمی‌کند. [1] [3]

AVEVA در دیتاشیت ادعای «unlimited IO» و «unlimited clients» دارد. این عبارت ظرفیت مهندسی‌شده برای ۳۰۰٬۰۰۰ تگ یا ۵۰ کاربر همزمان نیست؛ مستندات عمومی همراه آن benchmark، نرخ تغییر، مدل tag، سخت‌افزار، یا حدود concurrent session را منتشر نکرده‌اند. [3]

### 3. High Availability، redundancy، failover و recovery

System Platform از native redundancy و application serverهای redundant پشتیبانی می‌کند. مستندات redundancy، الگوی active/standby را شرح می‌دهند؛ یک engine در Active State و دیگری در Standby برای دراختیارگرفتن کنترل قرار می‌گیرد. [3] [5]

این الگو برای جلوگیری از توقف یک application engine مناسب است، اما از منابع عمومی بررسی‌شده نمی‌توان RTO، RPO، زمان دقیق failover، رفتار split-brain، quorum، تعداد nodeهای پشتیبانی‌شده یا تضمین همگام‌سازی Historian را استخراج کرد. برای پروژه باید این موارد در FAT و تست قطع شبکه، قطع server، restart service و بازگشت ارتباط RTU اندازه‌گیری شوند.

دیتاشیت و معماری نمونه، redundancy را برای application server نشان می‌دهند، نه اینکه همه اجزای ارتباطی و Historian به‌طور خودکار بدون طراحی جداگانه redundant باشند. [3] [4]

### 4. پروتکل‌ها و ارتباطات

دیتاشیت System Platform پشتیبانی از OPC UA، MQTT، DNP3، Modbus و IEC 60870 را فهرست می‌کند. [3]

مستندات AVEVA Telemetry Server می‌گویند این جزء با outstationها از طریق DNP3، IEC-60870 و/یا Modbus ارتباط می‌گیرد و داده را به Application Server متصل می‌کند. این الگو برای RTUهای پراکنده و جمع‌آوری تله‌متری مناسب است. [6] [7]

در منابع رسمی عمومی بررسی‌شده، «IEC 60870-5-101» و «IEC 60870-5-104» به‌عنوان دو profile جداگانه با جزئیات transport، addressing، time-tagging، spontaneous transmission و command semantics مستند نشده‌اند. بنابراین فهرست IEC 60870 را نباید بدون تست سازگاری، معادل تأیید هر دو profile دانست. این مورد در بخش gaps باقی می‌ماند.

OPC UA هم برای اتصال به Application Server و هم برای اتصال HMI به device یا back-end مستند شده است. InTouch می‌تواند OPC UA server endpoint باشد و داده tag و alarm را با ارتباط رمزنگاری‌شده در اختیار client قرار دهد. [8] [9]

MQTT در سطح System Platform به‌عنوان مسیر bidirectional برای IIoT/UNS و انتشار plant model آمده است. وجود MQTT در دیتاشیت به معنای اثبات جزئیات broker، QoS، retained message، ordering، offline queue، Sparkplug یا mapping دقیق کیفیت داده نیست. [1] [3]

### 5. مدل داده، tag/device/asset و کیفیت داده

مدل اصلی object-based است. Template تعریفی قابل استفاده مجدد برای یک device یا گروه device است و instance در runtime deploy می‌شود. این ساختار اجازه می‌دهد رفتار، attribute، alarm، منطق و نمایش یک نوع RTU یا تجهیز در چند سایت تکرار شود. [1] [10] [11]

برای مسئله ۵۰۰ سایت، مدل مناسب در System Platform باید hierarchy سایت/پست/فیدر/دستگاه/point را به object و template نگاشت کند. این جمله الگوی معماری است، نه ادعای وجود یک مدل آماده برق در محصول.

InTouch graphics دارای quality-processing و diagnostic indication است. این موضوع نشان می‌دهد کیفیت برای نمایش runtime در نظر گرفته شده است. بااین‌حال، منابع عمومی بررسی‌شده schema کامل quality code، تفاوت bad/uncertain/stale، رفتار quality در failover و نحوه نگهداری آن در Historian را ارائه نمی‌کنند. [9]

### 6. جمع‌آوری، buffering، timestamp و ذخیره تاریخی

InTouch می‌تواند tagها، alarmها و eventها را به AVEVA Historian بفرستد. ذخیره‌سازی می‌تواند در local historical log file با پسوند `.lgh`، در Historian، یا هر دو انجام شود و قابلیت store-and-forward برای historization دارد. [9]

Historian داده‌های time-series و alarm/event را نگه می‌دارد. دیتاشیت می‌گوید low-bandwidth communication، late-coming data و سیستم‌های دارای clock mismatch مدیریت می‌شوند و داده با resolution بالا ثبت می‌شود. [3]

منابع رسمی همچنین صفحه‌ای درباره buffered data در Application Server دارند و هشدار می‌دهند که فعال‌سازی buffering رفتار runtime بعضی قابلیت‌های History و Alarms را تغییر می‌دهد. این نکته برای شبیه‌ساز RTU مهم است: buffering باید با تست قطع لینک، backlog، ترتیب زمان رخداد و recovery بررسی شود. [12]

برای event، مستند Historian فیلد UTC timestamp زمان دریافت event توسط Historian و فیلد IsAlarm را نشان می‌دهد. این timestamp الزاماً timestamp تولیدشده در RTU نیست؛ در طراحی باید source timestamp، receive timestamp و quality جداگانه نگه‌داری شوند. [13]

مقدار دقیق buffer، مدت store-and-forward، نرخ ثبت، retention، فشرده‌سازی، partitioning و sizing برای ۳۰۰٬۰۰۰ تگ در منابع عمومی بررسی‌شده اعلام نشده است.

### 7. Alarm، event و audit trail

System Platform/OMI قابلیت‌های state-based alarming، alarm suppression، shelving، grouping و aggregation را معرفی می‌کند. این قابلیت‌ها برای کاهش nuisance alarm و اولویت‌بندی رخدادها در HMI به کار می‌روند. [3]

InTouch نمایش alarm را با severity و وضعیت‌هایی مانند unacknowledged، acknowledged و return-to-normal پشتیبانی می‌کند. HMI همچنین writeback و acknowledge alarm را برای کاربر ارائه می‌دهد. [9]

Historian می‌تواند alarm و event را ذخیره کند و OMI ابزار نمایش historical alarm/event دارد. [3] [14]

مستند Audit Trail برای System Platform از audit trail امن، تولیدشده توسط سیستم و timestampدار برای ثبت زمان و اقدام operator یاد می‌کند. این قابلیت برای traceability مفید است، اما retention، tamper evidence، export format، پوشش commandهای Telemetry Server و forwarding مرکزی باید در نسخه و مجوز واقعی پروژه بررسی شود. [15]

### 8. کنترل real-time و command/write

InTouch برای نمایش و کنترل فرایند بلادرنگ طراحی شده است و HTML5 web client نیز monitor، control و troubleshoot تجهیزات را توصیف می‌کند. [2]

InTouch از secured and verified writes مطابق 21 CFR Part 11 پشتیبانی می‌کند؛ کاربر متفاوت می‌تواند write را verify کند و هنگام write توضیح ثبت کند. این قابلیت برای کنترل‌های حساس الگوی مفیدی است. [9]

صفحه محصول System Platform می‌گوید commandها در مقصد validate می‌شوند تا تغییر غیرمجاز جلوگیری شود. این claim سطح کلی محصول است و جزئیات interlock، select-before-operate، timeout، retry، duplicate suppression، command authority و برگشت نتیجه برای IEC 60870/DNP3 در منابع عمومی استخراج نشد. [1]

برای SCADA برق، مسیر write باید مستقل از read طراحی و تست شود. نتیجه command، operator identity، زمان source و receive، کیفیت، timeout و acknowledgement باید در event/audit ثبت شوند.

### 9. امنیت، RBAC و تفکیک سطح دسترسی

InTouch از Windows Authentication بر پایه identity و group affiliation پشتیبانی می‌کند. همچنین AVEVA Connect برای identity management، نقش‌ها، گروه‌ها و permission access rules و SSO معرفی شده است. [9]

Application Server برای Galaxy authentication mode و object security مستندات جداگانه دارد. صفحه object security می‌گوید برای valueهایی که security آن‌ها قابل تنظیم است، security symbol نمایش داده می‌شود. [16] [17]

دیتاشیت System Platform، encrypted node-to-node TLS و single sign-on/authentication را فهرست می‌کند. [3]

این قابلیت‌ها الگوی جداسازی نقش‌های operator، supervisor، engineer و administrator را می‌دهند. اما در منابع عمومی بررسی‌شده ماتریس مجوز آماده برای site، feeder، device، tag و command، مدل multi-tenant، محدودیت ۵۰ session همزمان، و جزئیات MFA یا PAM تأیید نشده‌اند. اینها باید پیش از انتخاب محصول در کارگاه امنیت و تست نفوذ بررسی شوند.

### 10. API، SDK، extensibility و simulator/integration patterns

InTouch از .NET scripting، custom script DLL و interfaceهای OPC UA، OPC DA، SQL، SOAP، HTTP/S و .NET پشتیبانی می‌کند. بنابراین برای integration با شبیه‌ساز RTU، OPC UA و یک adapter/protocol gateway مستندترین مسیرهای اولیه هستند. [9]

System Platform در OMI از Python و C# برای runtime logic پشتیبانی می‌کند و OMI Apps قابل توسعه‌اند. [1]

System Platform و InTouch قابلیت template، symbol wizard، auto-build از ساختار PLC و device simulator/preview برای تست نمایش دارند. device simulator برای تست محتوای HMI و layout اثبات شده است، اما این منبع آن را به‌عنوان شبیه‌ساز کامل پروتکل IEC 101/104 یا DNP3 معرفی نمی‌کند. [3]

منابع عمومی بررسی‌شده API رسمی versioned برای مدیریت انبوه ۵۰۰ سایت، bulk provisioning، deployment pipeline، query تاریخی، یا مدیریت alarm را با قرارداد endpoint و محدودیت نرخ ارائه نمی‌کنند. وجود .NET/OPC/HTTP و scripting با وجود یک SDK عمومی و پایدار معادل نیست.

### 11. الگوی مناسب برای فاز اول RTU simulator

الگوی قابل استفاده این است که simulator به‌عنوان outstation یا منبع OPC UA در لایه ارتباطی قرار گیرد، Telemetry Server یا gateway داده را به Application Server/object model بدهد، application engineها منطق و quality/alarm را اجرا کنند و Historian داده، alarm و event را ثبت کند. InTouch/OMI فقط presentation، alarm response و command workflow را ارائه دهد. اجزای این زنجیره در معماری نمونه و دیتاشیت AVEVA دیده می‌شوند، اما پیاده‌سازی خاص پروژه هنوز طراحی نشده است. [3] [4] [6]

در simulator باید از ابتدا source timestamp، receive timestamp، sequence، quality، communication state، late data، reconnect، duplicate و command response تولید شود. اینها برای آزمون معماری از تولید صرف چند مقدار عددی مهم‌ترند.

## Architecture Lessons

1. **مدل‌سازی دارایی را بر tag naming صرف ترجیح دهید.** Template و instance به کاهش تکرار engineering و propagation تغییر کمک می‌کنند. برای ۵۰۰ سایت، templateهای versioned برای RTU، breaker، feeder و station بسازید و identity منطقی را از آدرس پروتکل جدا کنید. [1] [10]

2. **جمع‌آوری، پردازش و visualization را جدا کنید.** Telemetry/communication، application engine، Historian و HMI را لایه‌های مستقل در نظر بگیرید. این جداسازی، scale-out و تست fault domain را ساده‌تر می‌کند. [3] [4] [6]

3. **HA را برای هر fault domain طراحی کنید.** active/standby application engine مفید است، اما ارتباطات، repository، Historian و شبکه نیز failure mode جدا دارند. failover را با قطع فرآیندی و بازگشت تدریجی ارتباط تست کنید. [5]

4. **timestamp را چندگانه نگه دارید.** timestamp رخداد در RTU، timestamp دریافت gateway/Historian و زمان ثبت audit یک معنا ندارند. این تفکیک برای replay، alarm sequence و تحلیل کیفیت ضروری است. [3] [13]

5. **store-and-forward را بخشی از قرارداد داده بدانید.** برای شبکه‌های کم‌پهنای‌باند، مدت buffer، overflow، deduplication و late arrival باید در acceptance criteria باشد. [9] [12]

6. **write را از read سخت‌گیرانه‌تر کنید.** command authorization، validation در مقصد، verified write، acknowledgement و audit را به‌صورت یک workflow قابل مشاهده طراحی کنید. [1] [9] [15]

7. **پروتکل را بر اساس profile واقعی انتخاب کنید.** فهرست IEC 60870 در دیتاشیت برای تصمیم کافی نیست. IEC 60870-5-101 و -104، نوع timestamp و commandهای پروژه باید با simulator و RTU واقعی آزمون شوند. [3] [6]

8. **اظهار «unlimited» را به sizing تبدیل کنید.** ظرفیت واقعی باید با نرخ تغییر، تعداد historical points، alarm rate، query concurrency، تعداد client و failure/recovery workload اندازه‌گیری شود. هیچ benchmark معتبر عمومی برای عددهای هدف این پروژه در منابع بررسی‌شده پیدا نشد. [3]

## Risks/Unknowns

- ظرفیت تأییدشده برای ۳۰۰٬۰۰۰ تگ، ۵۰۰ سایت، ۵۰۰ دستگاه و ۵۰ کاربر همزمان عمومی نشده است. عبارت‌های «unlimited IO» و «unlimited clients» در دیتاشیت را نباید جایگزین sizing test کرد. [3]
- پشتیبانی دقیق IEC 60870-5-101 در برابر IEC 60870-5-104، transport، addressing، time-tagged types و command semantics در منابع عمومی به تفکیک تأیید نشده است.
- RTO/RPO، مدت failover، رفتار split-brain، quorum و recovery consistency بین redundant engines و Historian منتشر نشده است. [5]
- جزئیات quality code، source/receive timestamp propagation، buffer size، retention، compression، late-data policy و overflow behavior برای workload هدف کامل نیست. [3] [9] [12] [13]
- API/SDK عمومی versioned برای bulk configuration و مدیریت ۵۰۰ سایت از منابع بررسی‌شده اثبات نشده است. scripting و interfaceهای استاندارد با SDK مدیریت lifecycle یکی نیستند. [1] [9]
- جزئیات امنیتی مانند MFA، PAM، multi-tenancy، ماتریس مجوز per-site/per-command، audit export و tamper protection باید با مستندات نسخه و license واقعی بررسی شوند. [9] [15] [16]
- simulator معرفی‌شده در دیتاشیت برای preview/device simulation است؛ کامل‌بودن آن برای شبیه‌سازی RTU و protocol fault behavior اثبات نشده است. [3]
- نوع license و اجزای لازم برای Telemetry Server، Historian، OMI، InTouch و connectors می‌تواند معماری عملی را تغییر دهد؛ قیمت‌گذاری در محدوده این تحقیق نیست.

## Sources

[1]: https://www.aveva.com/en/products/system-platform/ "AVEVA System Platform product page"
[2]: https://www.aveva.com/en/products/intouch-hmi/ "AVEVA InTouch HMI product page"
[3]: https://www.aveva.com/content/dam/aveva/documents/perspectives/datasheets/Datasheet_SystemPlatform.pdf.coredownload.inline.pdf "AVEVA System Platform datasheet"
[4]: https://www.aveva.com/content/dam/aveva/documents/perspectives/flyers/Flyer_SampleArchitectureSystemPlatform.pdf.coredownload.inline.pdf "AVEVA System Platform sample architecture"
[5]: https://docs.aveva.com/bundle/system-platform/page/661477.html "System Platform redundancy"
[6]: https://docs.aveva.com/bundle/sp-appserver/page/612772.html "Configure I/O for AVEVA Telemetry Server"
[7]: https://docs.aveva.com/bundle/sp-appserver/page/612773.html "Telemetry Server data references"
[8]: https://docs.aveva.com/bundle/sp-appserver/page/689804.html "Configure the OPC UA server"
[9]: https://www.aveva.com/content/dam/aveva/documents/perspectives/datasheets/Datasheet_InTouchHMI.pdf.coredownload.inline.pdf "AVEVA InTouch HMI datasheet"
[10]: https://docs.aveva.com/bundle/sp-appserver/page/248507.html "Application Server templates"
[11]: https://docs.aveva.com/bundle/sp-appserver/page/248678.html "Deploy object instances"
[12]: https://docs.aveva.com/bundle/system-platform/page/about-buffered-data.html "Buffered data in Application Server"
[13]: https://docs.aveva.com/bundle/sp-historian/page/72365.html "Historian events"
[14]: https://docs.aveva.com/bundle/sp-omi/page/528595.html "Show historical alarms and events"
[15]: https://docs.aveva.com/bundle/system-platform/page/338382.html "System Platform audit trail"
[16]: https://docs.aveva.com/bundle/sp-appserver/page/248542.html "Set object security in Application Server"
[17]: https://docs.aveva.com/bundle/sp-appserver/page/248907.html "Changing security settings"
