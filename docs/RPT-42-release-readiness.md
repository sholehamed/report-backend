# RPT-42 — آماده‌سازی نسخه تحویل و دروازه انتشار

وضعیت: نسخه کاندید پذیرش فنی (نه تأیید نصب Production). ابتدا رفع دو ایراد
پیکربندی میزبان، سپس CI دقیق هر دو مخزن و پذیرش محیط مقصد. RPT-41 در
backend #194 و frontend #106 به main ادغام شد.

## شواهد مبنا (RPT-41)
| بررسی واقعی CI | نتیجه |
|---|---|
| Backend engine — run 50047642424 | 545/545؛ صفر Failed/Skipped |
| Backend paired HTTP — run 50047642422 | موفق |
| Backend native PDF — run 50047642365 | موفق |
| Frontend mock — run 50047621828 | 222/222 |
| Frontend live Angular/API/SQL — run 50047621883 | 22/22؛ fixture .NET 1/1 |
| Queue load در engine | 24 درخواست admission، 12 job یکتا، 4 میزبان، peak SQL running=3، حدود 192 MiB خروجی؛ admission 9827ms، drain 8200ms، صرفاً نمونه آزمایش CI |

این نتایج متعلق به نسخه قبل هستند؛ اجرای دوباره RPT-42 لازم است.
برای زمان ساخت گزارش توسط کاربر و کارایی روی دیتابیس شرکت baseline
قابل مقایسه ثبت نشده؛ اعداد آزمایش CI جایگزین آن نیستند.

## 1) اصلاحات RPT-42
- حذف رمز اتصال SQL Server از سورس؛ دریافت connection string از
  `ConnectionStrings:ReportSqlServer` (یا محیط `ConnectionStrings__ReportSqlServer`).
  در نبود مقدار، مسیر SQL Server به‌جای حساب/سرور پیش‌فرض خطای تنظیمات می‌دهد.
  همین مقدار برای EF در DbType=2 و Dapper موجود استفاده می‌شود.
  DbType=1 و تنظیمات PostgreSQL موجود تغییر نکرده؛ Dapper همچنان SQL Server است.
  مقدار اتصال نمونه IdentityDB در فایل قدیمی PostgreSQL نیز خالی شد (مصرفی در میزبان فعلی ندارد). رمزهای قبلی واقعی را در محیط مقصد تغییر دهید؛ حذف از نسخه جدید تاریخچه Git را پاک نمی‌کند.
- اعتبارسنجی عمر JWT و الزام exp و امضای معتبر؛ issuer/audience/key از
  همان نام‌های تنظیمات پیشین خوانده می‌شوند. تلورانس زمانی پیش‌فرض JWT حفظ می‌شود.
  توکن‌های منقضی یا فاقد exp باید مجدداً از Identity معتبر دریافت شوند.
- DemoRole در appsettings اصلی false؛ رفتار demo محلی صرفاً در Development
  با شرط موجود loopback و تنظیم صریح حفظ می‌شود. هیچ مسیر پذیرش demo در Production ایجاد نمی‌شود.
- تست اتصال پیکربندی‌شده و JWT معتبر، نامعتبر، منقضی و بدون exp؛ اضافه شدن
  مسیرهای تغییر به CI پذیرش جفت‌شده؛ ساخت مجدد بسته PDF و بررسی فونت/آفلاین.
- بدون تغییر schema، قوانین گزارش، محاسبات یا ساختار API. همه قابلیت‌های
  جدید production به‌صورت پیش‌فرض غیرفعال می‌مانند.

## 2) نصب روی محیط آزمایشی
1. از دیتابیس metadata و تنظیمات، فونت‌ها و فایل‌های خصوصی backup تهیه کنید.
   نسخه قبلی هر دو باینری و frontend و تنظیمات را کنار بگذارید. Restore را روی
   نمونه جداگانه تست کنید. از دسترسی اشتراکی/حساب SA برای اجرای عادی پرهیز کنید.
2. این اسکریپت‌ها صرفاً روی دیتابیس metadata اجرا شوند، نه دیتابیس منابع.
   برای ارتقای SQL Server موجود ابتدا وضعیت schema پایه را بررسی کنید؛
   اسکریپت‌ها جایگزین ساخت schema پایه نیستند. ترتیب:
   - RPT-04-permission.sql
   - RPT-06-output-design.sql، RPT-06B-output-columns.sql
   - RPT-08-charts.sql، RPT-09-filters.sql، RPT-10-join-conditions.sql
   - RPT-12-designer-settings.sql، RPT-17-source-system-filters.sql
   - RPT-31B-custom-query-storage.sql، RPT-32A-query-report-design.sql،
     RPT-32C3-composed-report-design.sql، RPT-33B1-parameter-profile.sql
   - RPT-35C3-independent-report.sql، RPT-36D1-independent-layout.sql،
     RPT-36E6b-export-job.sql
   نسخه PostgreSQL برای مراحل 31B به بعد در docs/sql موجود است؛ CI SQL
   واقعی برای SQL Server است و منبع SQL دلخواه بر پایه T-SQL است.
   وجود script PostgreSQL به معنی پشتیبانی کامل موتور از منبع PostgreSQL نیست.
3. در تنظیمات secret میزبان، DbType=2 برای metadata SQL Server،
   ConnectionStrings__ReportSqlServer، ValidIssuer، ValidAudience و
   IssuerSigningKey را از مدیر زیرساخت بگیرید. هیچ credential در فایل
   تنظیمات commit نشود. برای DbType=1 تنظیمات موجود DataBaseServer،
   DataBasePort، DataBaseUsername و DataBasePassword مربوط به metadata
   PostgreSQL است؛ در صورت استفاده از مسیر Dapper SQL، connection جدا همچنان لازم است.
4. روی ماشین دارای دسترسی دانلود، با نسخه .NET 9 و اسکریپت موجود
   `scripts/publish-offline-pdf.ps1` بسته را publish کنید. بسته Chromium و
   فونت را با همه فایل‌های جانبی و مجوز اجرا منتقل کنید. Poppler و OTS را در
   صورت نیاز از payload تأیید‌شده طبق مستندات RPT-36E4s، RPT-36E8c3،
   RPT-36E14a/b provision کنید؛ در Windows native Poppler باید جداگانه تأیید شود.
5. روی مقصد با حساب سرویس، قبل از startup:
   ```powershell
   dotnet ./web.dll --verify-pdf-runtime
   dotnet ./web.dll --verify-pdf-runtime --require-tools
   ```
   خروج با صفر فقط تأیید ابزار چاپ است، نه اتصال Identity یا دیتابیس.
6. build فرانت عادی/شرکتی طبق مستند frontend همین مرحله؛ build:mock فقط
   برای آزمایش محلی است. نسخه‌های backend/frontend را به‌صورت جفت ثبت کنید.

## 3) ترتیب فعال‌سازی، فقط پس از Identity و schema معتبر
- همه flagها ابتدا false/missing. ابتدا Legacy smoke، سپس Query draft/metadata/preview
  و query/composition designs با نقش مجاز (EnableCustomQueryDrafts،
  EnableCustomQueryMetadata، EnableCustomQueryPreview، EnableQueryReportDesigns،
  EnableComposedQueryPreview، EnableComposedReportDesigns؛ CustomQueryAuthorRoles
  لیست GUID نقش‌های مجاز است، نه شماره membership).
- سپس profiles/lookups/cascades، IndependentDatasetDesigns و
  IndependentDatasetLookups؛ هر مسیر پیش‌نیازهای Report:Enable* خودش را دارد.
- سپس EnableIndependentTableLayouts، EnableTableFooterDatasetTotals،
  EnableIndependentPrintSettings، EnableIndependentPrintPdfPreview و
  ReportExport:Pdf:Enabled؛ پس از آزمون صفحه چاپ، Pivot/Expressions/Visual با
  EnableIndependentPivotPreview، EnableIndependentLayoutExpressions،
  EnableIndependentVisualLayout و پرچم‌های متناظر frontend.
- Jobs و Pivot export جداگانه: فعلاً فعال نکنید. پرچم به تنهایی مسیر HTTP
  یا worker را ثبت نمی‌کند. پس از تأیید واقعی Identity و composition root
  از مستندات RPT-36E9b/d/e3/f/i و RPT-37p استفاده کنید؛
  منابع فایل private، quota/TTL، retention و queue lease باید قبل از admission
  بررسی شوند. مراحل فعال‌سازی را ثبت کنید؛ هیچ token، SQL خام، داده گزارش یا
  secret در log/سند پذیرش قرار نگیرد.

## 4) پذیرش و rollback
- [x] RPT-41: الگوهای چهارگانه PDF، 39 صفحه mapping، تست ساختاری مصنوعی.
- [ ] RPT-42: همه workflowهای مربوط به head جدید هر دو مخزن، از جمله
  backend engine/paired HTTP/native PDF و بسته آفلاین، frontend mock/live/production build.
- [ ] Identity واقعی: نقش جاری با GUID معتبر و membership فعال، user/org
  و انقضای JWT، revoke/تغییر نقش یا سازمان، denial سمت server؛
  ExternalService.GetCurrentRoleGuid هنوز TODO(company) دارد.
  IIndependentExportIdentityAuthority و IIndependentExportAuthenticatedCaller
  واقعی و wiring صریح MapIndependentExportJobs/MapIndependentPivotExports،
  AddIndependentExportJobRuntime و HostedProcessing قبل از فعال‌سازی لازم‌اند.
  هیچ فرضی درباره mapping Role gkey به GUID یا claim جدید بدون قرارداد شرکت نداریم.
- [ ] دو کاربر/سازمان و منبع read-only؛ تست field denial، دسترسی مستقیم، تغییر schema،
  ویرایش همزمان، empty/zero denominator، عدم افشای جزئیات SQL، لغو/دانلود و TTL.
- [ ] فایل فارسی در Windows مقصد، RTL و فونت، جمع کل مستقل از نمونه،
  باز کردن Excel و CSV، صفحات بزرگ، اندازه‌گیری زمان کاربر. قالب واقعی آزمایشگاه
  با schema و محاسبات مصوب؛ جزئیات صفحه‌بندی که RPT-41 deferred کرده تأیید شوند.
- [ ] ظرفیت، زمان پاسخ، backup/restore، ثبت نسخه و پذیرش توسط مسئول فرآیند.

در rollback ابتدا admission/worker/UI featureها را غیرفعال کنید و job درحال اجرا
را طبق رویه مدیریت کنید؛ flag off به معنی cancellation فوری نیست. سپس
فرانت و بک هم‌نسخه قبلی را بازیابی کنید. schema افزایشی را به‌صورت خودکار حذف
نکنید؛ در صورت نیاز به restore، پس از توقف writerها و تأیید مالک داده، backup
سازگار metadata/private files را بازیابی کنید. credential افشاشده هرگز به
نسخه قبلی بازگردانده نشود؛ در صورت rollback، secret امن مجدداً تنظیم شود.

## نتیجه
انتشار Production با Identity فعلی و قالب‌های واقعی تأییدنشده مسدود است.
گیت‌های بالا به‌صورت صریح باز هستند. تأیید CI اجازه merge تغییرات فنی را می‌دهد،
نه اعلام تکمیل نصب و بهره‌برداری. پس از دریافت قرارداد Identity و بازبینی واقعی
کاربر، فقط همان بخش‌های باقی‌مانده انجام شوند.
