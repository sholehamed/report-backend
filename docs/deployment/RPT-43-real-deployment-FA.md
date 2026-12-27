# RPT-43 — راه‌اندازی واقعی گزارش‌ساز و نقش ادمین

مبنا: report-backend/frontend RPT-42 روی main؛ هیچ محیط Mock یا دیتابیس موقت
لازم نیست. این راهنما و Seed بر اساس سورس واقعی report-backend و
hemo-backend-asd (Domain/Entities و Infrastructure/Data/HemoDemoSeed.cs و
HemoAdminIamSeed.cs) تهیه شده‌اند. **اسکریپت روی دیتابیس شرکت اجرا نشده**؛
سازگاری schema مقصد، Swagger واقعی و قرارداد Identity باید تأیید شوند.
در محیط فعلی SQL Server و .NET SDK برای اجرای تست SQL موجود نیست.

## ۱. نصب در هر میزبان (Windows x64/IIS فرض شده)

**گیت انتشار مهم:** پروژه موجود net9.0 و Angular 19 است. طبق سیاست رسمی
مایکروسافت (https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core)
پشتیبانی .NET 9 در ۱۰ نوامبر ۲۰۲۶ پایان یافته و Angular نیز نسخه ۱۹ را دیگر
پشتیبانی نمی‌کند (https://angular.dev/reference/releases). جدول زیر فقط نیازهای
ساخت نسخه موجود را توضیح می‌دهد، نه توصیه نصب production با runtime خارج از
پشتیبانی. برای انتشار واقعی باید ابتدا ارتقا به .NET 10 LTS و Angular نسخه
پشتیبانی‌شده، همراه با تست CI جفت‌شده، انجام شود؛ سپس Hosting Bundle/SDK
و build tools نسخه مقصد نصب شوند. نصب ابزار برای نسخه موجود مانع Identity
را رفع نمی‌کند.

| سیستم | پیش‌نیاز |
|---|---|
| سیستم Build دارای اینترنت | .NET 9 SDK، Node 22، PowerShell 7، Git، npm ci |
| سرور برنامه | ASP.NET Core 9 Hosting Bundle برای IIS یا ASP.NET Core Runtime برای اجرای مستقیم، IIS در صورت استفاده |
| سرور دیتابیس | SQL Server موجود (جدا از منبع داده) و دیتابیس metadata گزارش‌ساز؛ SSMS روی سیستم مدیر |
| سرور بک‌اند | بسته Chromium + Playwright driver + Vazirmatn (داخل Publish؛ نیاز به Chrome سیستم نیست) |
| سرور بک‌اند، خروجی PDF چندتکه | بسته تأییدشده Poppler شامل pdfunite و pdfinfo با فایل‌های جانبی و مجوز؛ نسخه Windows واقعی هنوز نیاز به پذیرش دارد |
| سرور بک‌اند، آپلود فونت | OTS و isolation مورد تأیید، مسیر خصوصی ذخیره و work؛ تا قبل از پذیرش Windows فعال نشود |
| سرور فرانت | فقط خروجی استاتیک Angular، وب‌سرور با SPA fallback؛ Node لازم نیست |

## ۲. دیتابیس‌ها

- Identity DB: فقط برای Seed نقش و منو و API. اسکریپت این پوشه روی این DB است.
- Report metadata DB: دیتابیس قبلی گزارش‌ساز (مثلاً ASD_Report)، نه Identity.
  ابتدا backup و restore روی نسخه مستقل، سپس بررسی schema پایه. MigrateAsync در
  میزبان گزارش‌ساز فعلاً کامنت شده؛ schema خودکار ساخته نمی‌شود. برای DB کاملاً
  جدید باید schema پایه موجود پروژه تهیه شود؛ این اسکریپت‌های افزایشی baseline نیستند.
- Source DB(s): دیتابیس‌های واقعی شرکت، با login اختصاصی read-only و SELECT
  محدود به view/tableهای مصوب. از sa یا حساب مالک دیتابیس برای منبع استفاده نکنید.

اسکریپت‌های افزایشی را به ترتیب روی **Report metadata DB** و با حساب مجاز اجرا
کنید: RPT-04-permission.sql، RPT-06-output-design.sql، RPT-06B-output-columns.sql،
RPT-08-charts.sql، RPT-09-filters.sql، RPT-10-join-conditions.sql،
RPT-12-designer-settings.sql، RPT-17-source-system-filters.sql،
RPT-31B-custom-query-storage.sql، RPT-32A-query-report-design.sql،
RPT-32C3-composed-report-design.sql، RPT-33B1-parameter-profile.sql،
RPT-35C3-independent-report.sql، RPT-36D1-independent-layout.sql،
RPT-36E6b-export-job.sql. همه در ../sql/ هستند؛ ابتدا وضعیت schema موجود و
دستورهای هر فایل را بازبینی کنید. هیچ اسکریپتی روی دیتابیس منبع اجرا نشود.
SQL Server مسیر اصلی فعلاً تأییدشده است.

## ۳. Build و انتقال آفلاین (داخل report-backend)

روی سیستم Build Windows x64:

```powershell
pwsh -File .\scripts\publish-offline-pdf.ps1 -Output C:\Publish\ReportBackend
```

این اسکریپت خروجی framework-dependent می‌سازد و Chromium/فونت فارسی را
یک‌بار دانلود می‌کند؛ کل خروجی را به سرور منتقل کنید، شامل فایل پوشه پنهان
.playwright، manifest و Resources. در سرور نیازی به نصب سراسری Chromium نیست.
اگر ابزارهای Native برای PDF چندتکه لازم‌اند، با payload معتبر Windows:

```powershell
pwsh -File .\scripts\package-offline-pdf-tools.ps1 -ResourcesRoot C:\Publish\ReportBackend\Resources -PayloadSource C:\Trusted\Poppler
```

ساختار payload: bin/pdfunite.exe، bin/pdfinfo.exe، فایل‌های runtime موردنیاز
و LICENSES.txt. این اسکریپت دانلود یا تأیید ناشر نمی‌کند؛ توزیع معتبر را
مدیر زیرساخت تهیه کند. برای OTS، فقط پس از پذیرش isolation واقعی ویندوز:
```powershell
pwsh -File .\scripts\package-offline-ots.ps1 -Source C:\Trusted\OTS -Output C:\Publish\ReportBackend\Resources\FontSanitizer
```
پوشه OTS باید ots-sanitize.exe، LICENSE.txt و وابستگی‌های هم‌مکان معتبر
داشته باشد و مقصد از قبل موجود نباشد. جزئیات RPT-36E4s/u و RPT-36E14b.
در مقصد (با هویت حساب سرویس و از فولدر Publish):
```powershell
dotnet .\web.dll --verify-pdf-runtime
dotnet .\web.dll --verify-pdf-runtime --require-tools
```
اولی Chromium/فونت، دومی ابزارهای Native را هم بررسی می‌کند. در production
sandbox غیرفعال نشود. Windows native Poppler/OTS هنوز تأیید عملی مقصد را می‌خواهند.

## ۴. تنظیم بک‌اند و Gateway

در secret/env حساب سرویس یا IIS (نه Git)، مقادیر واقعی زیر را تنظیم کنید:
- DbType=2
- ConnectionStrings__ReportSqlServer: اتصال metadata DB (حساب برنامه، بدون مجوز sa)
- Report_URL=http://127.0.0.1:1006 و Report_GRPCUrl=http://127.0.0.1:1007
  برای اجرای مستقیم و Gateway همان میزبان. اگر Gateway روی میزبان دیگری است،
  آدرس IP خصوصی صحیح را bind کنید و Firewall را به Gateway مجاز محدود کنید.
  میزبان فعلی Kestrel این دو متغیر را به‌عنوان IP:port می‌خواند، نه فقط ASPNETCORE_URLS.
  برای IIS ابتدا مدل میزبانی/Reverse Proxy و binding را در محیط مقصد تأیید کنید؛
  ساده‌ترین حالت فعلی اجرای process پشت Gateway با HTTP داخلی و TLS روی Gateway است.
- ValidIssuer، ValidAudience، IssuerSigningKey: دقیقاً تنظیمات Identity؛
  JWT باید exp معتبر داشته باشد. کلید و ConnectionString را در Git/چت نگه ندارید.
- ASPNETCORE_ENVIRONMENT=Production، Report__EnableDemoRole=false،
  Report__EnableDemoOrganization=false. در شبکه واقعی همه درخواست‌های کاربران
  باید از Gateway دارای کنترل مجوز عبور کنند؛ API مستقیم فقط در شبکه خصوصی
  و از Gateway قابل‌دسترسی باشد، چون میزبان مسیرهای قدیمی را به Gateway واگذار کرده است.

برای بررسی Swagger از ماشین Gateway یا سرور برنامه:
```powershell
dotnet .\web.dll
# روی نشست جداگانه PowerShell 7، داخل source docs/deployment
pwsh -File .\Verify-ReportOpenApi.ps1 -BaseUrl http://127.0.0.1:1006
```
آدرس actual: /api/specification.json . Manifest از 176 جفت method/path متصل
در RPT-42 استخراج شده؛ در صورت تفاوت، SQL را اعمال نکنید. Jobs/Pivot download
در میزبان اصلی RPT-42 هنوز Map نشده‌اند؛ عمداً در manifest نیستند.

## ۵. Seed واقعی در Identity (SQL Server)

1. در SSMS دیتابیس Identity را انتخاب و backup کنید. فایل
   Report-Identity-Admin-Seed.sql با Apply=0، پیش‌فرض فقط SELECT می‌زند و inventory
   منو/API/Role/SubSystem/OrgLocation را نشان می‌دهد.
2. ExpectedDatabase، AuditUserGUID (ادمین انجام‌دهنده تغییر)، UserGUID (کاربر موجود هدف)،
   ReportSubsystemGUID (زیرسیستم اختصاصی گزارش؛ نه GUID Identity) و RoleOrgGUID
   (سازمان واقعی) را مشخص کنید. برای نقش عمداً سراسری AllowGlobalRole=1.
   اگر زیرسیستم وجود ندارد، یک GUID اختصاصی جدید انتخاب کنید و CreateSubsystem=1،
   ReportHost و ReportPort مطابق مسیر قابل دسترسی از Gateway را بدهید.
   در صورت وجود زیرسیستم، اسکریپت آن را تغییر نمی‌دهد.
   اگر UserGUID مشخص شود، UserRole برای همان کاربر و سازمان هم ساخته می‌شود.
   MembershipOrgGUID به‌صورت پیش‌فرض RoleOrgGUID است؛ برای نقش جهانی حتماً
   سازمان عضویت مشخص شود. MembershipExpiresAt در صورت NULL یک سال بعد،
   طبق زمان محلی SQL Server است (اگر زمان محلی Identity متفاوت است تاریخ صریح بدهید).
   برای ایجاد **عضویت جدید**، پسوند واقعی امضای UserRole.GetSign در سورس/تنظیمات
   Identity شرکت و فرهنگ واقعی Identity لازم است؛ کلید JWT جایگزین آن نیست.
   مقدار را فقط در نشست خصوصی و مجاز SSMS (ترجیحاً با binding پارامتر از ابزار امن)
   تنظیم کنید، هرگز در Git/چت یا script ذخیره‌شده قرار ندهید:
   ```sql
   EXEC sys.sp_set_session_context
       @key=N'ReportUserRoleSignSuffix',
       @value=N'<actual Identity UserRole signing suffix>';
   ```
   در فایل SQL، IdentitySigningCulture را با فرهنگ واقعی Identity یکی کنید
   (پیش‌فرض en-US). اسکریپت با SQL Server 2019+ یک عضویت فعال موجود را دوباره
   hash می‌کند تا سازگاری فرمول/پسوند/فرهنگ تأیید شود؛ اگر مطابقت پیدا نشود،
   کل transaction rollback می‌شود. در پایان نشست مقدار session context را پاک کنید:
   ```sql
   EXEC sys.sp_set_session_context @key=N'ReportUserRoleSignSuffix',@value=NULL;
   ```
3. پس از تأیید manifest و schema، ConfirmLiveSwagger=1 و Apply=1؛ در maintenance
   window اجرا شود (جدول‌های IAM قفل انحصاری می‌گیرند تا MAX+1 با writerهای دیگر
   تداخل نکند). قبل از Apply در صورت انتساب کاربر، تمام writerهای Identity را
   متوقف کنید و تمام instanceها را پس از پایان restart کنید: HEMO حافظه process-local
   برای Gkey عضویت دارد. عملیات یک transaction است و در خطا rollback.
   اجرای مجدد فقط لینک‌های فقدان‌یافته را اضافه می‌کند؛ عضویت فعال موجود را
   تغییر نمی‌دهد و دسترسی soft-deleted/عضویت لغوشده یا منقضی را احیا نمی‌کند.
4. نتیجه: نقش ادمین گزارش‌ساز با Gkey غیررزرو، 23 منو/route (8 صفحه visible
   زیر root و فرم‌های hidden)، 176 API واقعی، MenuApi و RoleAccess صریح
   (نه مجوز کل منو). APIهای جدید private/intranet-only و logging payload خاموش
   هستند؛ APIهای موجود تغییر نمی‌کنند. GrantIdentityRoleRead=1 صرفاً API موجود
   GET /Identity/Role/FindAll را برای صفحه مجوز فیلدها اضافه می‌کند؛ اگر Identity
   policy دیگری دارد آن را جداگانه بازبینی و در صورت لزوم 0 کنید. هیچ دسترسی
   به مدیریت سایر نقش‌ها/کاربران یا endpointهای HEMO اضافه نمی‌شود.
5. GUID خروجی ReportAdminRoleGUID را یادداشت کنید. اگر UserGUID وارد شده باشد،
   خروجی UserRoleGUID، UserRoleGkey، MembershipOrganizationGUID، MembershipExpiresAt
   و MembershipCreated نیز دارد؛ کاربر جداگانه نیاز به انتساب نقش ندارد.
   اگر UserGUID خالی است، فقط نقش provision می‌شود. در صورت عدم تطابق امضا
   با Identity شرکت، ابتدا قرارداد واقعی را بررسی کنید؛ رکورد بدون Sign یا
   با Sign جعلی نسازید. پس از Seed از مسیر معمول Identity تنظیمات
   Gateway را refresh/publish کنید (در HEMO-ASD UpateApiList وجود دارد؛ روش شرکت
   را تأیید کنید، زیرا عملیات sync ممکن است سایر subsystemهای active را هم
   تغییر دهد). سپس logout/login، انتخاب نقش و مسیر /Report را بررسی کنید.
6. مجوزهای field در خود Report (Permission جدول metadata) جدا هستند؛
   در FieldPermissions فقط ستون‌های موردنیاز هر RoleGUID را بدهید.
   نقش Admin سیستمی Identity و superadmin Gkey=1 داده نمی‌شود.

### مانع فعلی Identity: Seed به تنهایی کافی نیست

RPT-42 در ExternalService.GetCurrentRoleGuid برای production صریحاً TODO دارد.
در HEMO-ASD مطابق AuthService، token امضاشده claimهای Id و UserRoles دارد؛
header UserRole مقدار **UserRole.Gkey** است، نه Role.Gkey یا Role.GUID.
UserRoleService.GetUserRoleInfoByGkey این را به RoleGUID/OrgLocationGUID تبدیل
می‌کند، اما HTTP GetCurrentUserRoles فعلی فقط نام‌ها و Gkey عضویت را برمی‌گرداند.
در Report همچنین سازمان از claim OrgLocationGUID خوانده می‌شود و در نبود آن
fail-closed است. بنابراین برای اجرای واقعی باید قرارداد Identity شرکت
یک endpoint/service معتبر برای membership فعال جاری با user/role/org/expiry
و وضعیت فعال فراهم کند؛ بررسی مالکیت user، claim عضویت انتخابی، انقضا، revoke
و سازمان سمت سرور لازم است. به header یا GUID ارسال‌شده توسط فرانت اعتماد نکنید.
در صورت نبود این endpoint، یک integration read-only با view/service اختصاصی
و قرارداد schema واقعی شرکت طراحی شود، نه اتصال با sa یا bypass. بدون این
مرحله طراحی/اجرای گزارش واقعی نباید فعال شود.

## ۶. فعال‌سازی پس از آماده شدن Identity واقعی

در appsettings محیط مقصد زیر Report و فقط پس از ثبت RoleGUID فوق،
CustomQueryAuthorRoles را به آرایه GUID واقعی تنظیم کنید. Feature switchها را
در گام‌های زیر فعال و با نقش مجاز بررسی کنید:
- EnableCustomQueryDrafts, EnableCustomQueryMetadata, EnableCustomQueryPreview,
  EnableQueryReportDesigns, EnableComposedQueryPreview, EnableComposedReportDesigns.
- EnableReportParameterProfiles, EnableParameterTableLookups, EnableParameterViewLookups,
  EnableParameterFkSuggestions, EnableParameterCascades, EnableParameterQueryLookups,
  EnableParameterQueryInputBindings, EnableIndependentDatasetDesigns, EnableIndependentDatasetLookups.
- EnableIndependentTableLayouts, EnableTableFooterDatasetTotals,
  EnableIndependentPivotPreview, EnableIndependentLayoutExpressions, EnableIndependentVisualLayout.
- بعد از preflight و تنظیم Resources، EnableIndependentPrintSettings,
  EnableIndependentPrintPdfPreview و ReportExport:Pdf:Enabled=true.
- Jobs و Pivot download خاموش تا wiring واقعی Identity authority، endpoints،
  private storage و worker طبق RPT-42 تأیید شود. آپلود فونت نیز تا provisioning
  امن OTS/Storage/role allowlist خاموش باشد.

## ۷. فرانت (داخل report-frontend)

environment.Mapna.ts برای build شرکتی. apiUrl و devUrl هر دو **Gateway واقعی**
(نه endpoint مستقیم backend) باشند؛ SystemGUID و SubPath=/Report مطابق
Identity شرکت حفظ شوند. پس از آمادگی backend:
```typescript
independentPivotPreviewEnabled: true,
independentExpressionEditorEnabled: true,
independentVisualLayoutEnabled: true,
independentExportJobsEnabled: false,
independentPivotExportEnabled: false,
```
```powershell
npm ci
npm run mapna
```
انتقال dist/sakai-ng/browser به مسیر hosting /Report به همراه SPA rewrite؛
URL اصلی مطابق Reverse Proxy شرکت. برای اجرا روی سیستم توسعه:
environment.ts را با آدرس Gateway واقعی تنظیم کنید، npm start (نه start:mock).
پس از ورود از Identity، مسیر منابع اطلاعاتی → ثبت منبع با login محدود →
تعریف جدول/view و label فیلدها → FieldPermissions برای نقش → دیزاینر →
مدیریت کوئری SQL / طراحی گزارش ترکیبی / طراحی گزارش چند مجموعه داده.
مراحل از پذیرش governance شرکت، چک SQL، Identity revoke، فارسی/PDF و access-denial
عبور کنند. این مستند اعلام آمادگی کامل production نیست.
