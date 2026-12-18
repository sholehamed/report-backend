# RPT-47 — امکانات گزارش‌ساز فعال در اجرای واقعی

در composition root برنامه اصلی (web/Program.cs)، تمام capability flagهای
محصول در ReportFeatures فعال می‌شوند؛ مقدار false قدیمی مانع نمایش/اجرای
قابلیت نمی‌شود. آزمون‌های ایزوله همچنان می‌توانند همان guardها را جداگانه
آزمایش کنند. هیچ flag هویت محلی، demo، مجوز، فیلتر سازمان، فیلد مجاز یا
محدودیت SQL حذف یا فعال نمی‌شود. Role GUID و encryption key را به‌عنوان
تنظیم امنیتی حفظ کنید؛ آن‌ها feature flag نیستند.

## اجرای واقعی با SQL Server موجود و Identity محلی

- ابتدا schema metadata را به روش RPT-45 و سپس RPT-46 ارتقا دهید.
- اجرای RPT-44 با GUID کاربر/نقش/سازمان واقعی، رمز خصوصی و آدرس loopback؛
  front `npm run start:local`، بدون mock داده گزارش.
- `Report:CatalogConnections:EncryptionKey` همان کلید ۳۲ بایتی ثابت و
  AllowedHosts همان فهرست مجاز سرورهای SQL است. اگر قبلاً ذخیره نشده، طبق
  مستند RPT-46 یک‌بار بسازید، نه در هر startup.
- کوئری، composition، پارامتر، lookup/cascade، دیتاست، جدول، جمع کل،
  فرمول، Pivot، طراحی بصری، چاپ و خروجی همگی از سمت host فعال هستند.
- صف خروجی با DbContext مستقل متصل به metadata واقعی، worker و maintenance
  ثبت می‌شود. در localhost فقط owner دقیق از تنظیمات RPT-44 قابل claim،
  recover، expire/cleanup، cancel و مشاهده است؛ ظرفیت کل دیتابیس همچنان
  رعایت می‌شود. کاربران دیگر یا نقش/سازمان دیگر قابل impersonate نیستند.
  این authority فقط برای Development و یک عضویت مصوب اپراتور است، نه شرکت.
- مسیرهای پیش‌فرض محلی storage/artifact/render/spool/pdf/font در
  `LocalApplicationData/ReportBuilder/LocalRuntime/<database-and-owner-hash>/`
  ساخته و بین دیتابیس/ownerهای متفاوت جدا می‌شوند. مسیر صریح اپراتور
  مقدم است و باید خصوصی، موجود، دارای ACL و quota مناسب باشد.
- Chromium و فونت‌های مجاز را طبق مستند RPT-36E4c provision کنید؛ برای
  PDF چندصفحه‌ای صف، ابزارهای native merger و inspector طبق RPT-36E8c3.
  وجود این ابزارها را با `dotnet ./web.dll --verify-pdf-runtime --require-tools`
  بررسی کنید. فعال بودن قابلیت به معنی نصب ابزار نیست.
- مدیریت فونت در local menu اضافه شده؛ upload واقعی فقط با OTS bundle
  تأییدشده و isolation launcher نصب‌شده قابل اجرا است. RequireIsolationLauncher
  همچنان اجباری است. برای نصب Linux طبق RPT-36E4u، برای Windows یک
  حیطه native launcher مورد تأیید سازمان لازم است. فایل غیرایزوله رد می‌شود.

## اجرای شرکت

- سرویس واقعی Identity باید active role و organization را resolve کند.
  AuthorRoles / ReportUseRoles در ReportExport:Fonts و
  Report:CustomQueryAuthorRoles / Report:CatalogConnections:AdminRoles
  لیست مجوزهای نقش هستند، نه feature flag.
- برای صف و دانلود Pivot علاوه بر Identity درخواست، در composition root
  قبل از ReportExportHost.Configure دو سرویس معتبر شرکت
  IIndependentExportAuthenticatedCaller و IIndependentExportIdentityAuthority
  ثبت شوند؛ authority باید عضویت و مجوز فعلی را مجدداً برای هر عملیات
  بررسی کند، حتی زمانی که HttpContext وجود ندارد. بدون آن‌ها endpoints
  fail closed می‌کنند؛ هیچ worker با هویت ساختگی شرکت ثبت نمی‌شود.
- مسیرهای private storage در ReportExport:Jobs:Storage:Root,
  Renderer:Root, Spool:Root, StreamingPdf:WorkingRoot,
  Fonts:Storage:Root و Fonts:Sanitizer:WorkRoot پیش از اجرا provision شوند.
- Backend routes /Report/IndependentExportJobs و
  /Report/IndependentPivotExports/Download و /Report/CustomPrintFonts
  و چهار API RPT-46 را در Api/MenuApi و policy خصوصی Gateway مطابق نقش مجاز
  اضافه کنید. منوی مدیریت فونت /Report/CustomPrintFonts است. نقش و دسترسی
  شرکت خودکار تغییر نمی‌کند.
- برای محیط شرکت، build عادی یا npm run mapna؛ دیگر هیچ flag فرانت لازم نیست.
