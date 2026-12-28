# یافته‌های تحقیق: GUI مهندسی، اپراتوری و ارتباط بین مراکز

## نتیجه معماری

برای SCADA مرکزی برق، دو محیط کاربری با هدف‌های متفاوت مناسب‌تر است:

1. **Engineering/Admin Desktop** برای مهندس سیستم و مدیر سامانه: تعریف Site/Substation/Voltage Level/Device/Point، مدیریت اتصال‌ها و پروتکل‌ها، تعریف سیگنال‌ها، ساخت و ویرایش SLD، نگاشت نقاط به نمادها، پیکربندی Alarm/Event، تست و Commissioning و مدیریت کاربران.
2. **Web Operator Client** برای اپراتور: مشاهده وضعیت زنده، SLD عملیاتی، تغییرات نقاط، Alarm/Event، وضعیت ارتباط، فیلتر بر اساس محدوده دسترسی و در آینده عملیات کنترل‌شده.

این جداسازی به معنی دو هسته داده نیست. هر دو محیط باید از API و مدل canonical مشترک استفاده کنند و مجوزها، audit و versioned configuration در سرویس مرکزی اعمال شود.

## شواهد محصولات و منابع

- راهنمای Eaton درباره Substation Automation، SCADA را سامانه سازمانی پایش و کنترل معرفی می‌کند و برای آن Single-Line Diagram تعاملی، صفحات جزئیات، real-time trending، historian و alarm/event management را شرح می‌دهد. همان منبع HMI محلی/وبی و ابزارهای commissioning مانند مشاهده مقدارهای زنده و شبیه‌سازی مقدار را از قابلیت‌های محیط محلی می‌داند.
- Eaton Visual T&D قابلیت‌هایی مانند نمایش جدولی مقادیر جاری، برجسته‌سازی تغییرات، trend کاربر، دسترسی granular، ابزارهای کامل ترسیم SLD، shape library صنعت برق و Alias Resolution برای نگاشت خودکار نقاط ارائه می‌کند. این الگو از وجود یک Engineering/Configuration capability مجزا از نمایش اپراتوری پشتیبانی می‌کند.
- راهنمای Schneider Power SCADA Operation بین ابزارهای طراحی/Engineering، Runtime Client و Power SCADA Anywhere تمایز می‌گذارد و برای Power SCADA ابزارهای تخصصی Advanced One-Line، Power Graphics، I/O Device Manager، نمایش one-line، alarm/event، trend و Tag Viewer را فهرست می‌کند.
- گزارش مقایسه محصولات پروژه نیز الگوهای client/server، HMI، configuration، alarm/event، API و asset/point model را در WinCC OA، AVEVA، ABB، OSI/Emerson و Schneider/GE نشان می‌دهد. این شواهد برای انتخاب مستقیم محصول یا اثبات benchmark ظرفیت به‌کار نمی‌روند؛ فقط مبنای تصمیم معماری هستند.

## TASE.2 / ICCP

TASE.2 که با نام ICCP و IEC 60870-6 نیز شناخته می‌شود، برای تبادل داده بین مراکز کنترل برق و سامانه‌های utility استفاده می‌شود. منبع Oracle آن را برای تبادل داده‌های real-time و historical، measured values، scheduling data و operator commands بین control centerها، EMS، DMS، نیروگاه‌ها و سامانه‌های utility شرح می‌دهد و به نقش‌های client/server و امکان Secure ICCP روی TLS اشاره می‌کند.

TASE.2 در فاز اول پیاده‌سازی نمی‌شود. برای فازهای نهایی باید به‌عنوان **Inter-Control-Center Adapter** مستقل طراحی شود؛ این Adapter نباید با IEC 104 field acquisition یکی شود. موضوعاتی مانند bilateral table، data set/object model، role و direction، کیفیت و timestamp، command permissions، TLS/certificate، reconnect، timeout، failover، rate limit، audit و conformance/interoperability test باید در design و FAT جداگانه مشخص شوند.

## منابع بیرونی

1. Oracle Utilities — What is ICCP / TASE.2: https://www.oracle.com/ae/utilities/ot-integration/what-is-iccp/
2. Eaton — Fundamentals of Substation Automation: https://www.eaton.com/us/en-us/products/utility-grid-solutions/grid-automation-system-solutions/fundamentals-of-substation-automation.html
3. Eaton — HMI/SCADA software / Visual T&D: https://www.eaton.com/mx/en-us/digital/brightlayer/brightlayer-utilities-suite/HMI-SCADA-software.html
4. Schneider Electric — Power SCADA Operation 9.0 System Guide: https://download.se.com/doc/7EN02-0413/Power%20SCADA%20Operation%209.0%20System%20Guide.pdf
