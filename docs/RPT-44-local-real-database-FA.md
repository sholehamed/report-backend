# اجرای محلی با دیتابیس واقعی و بدون Identity شرکت

این پروفایل Development، برخلاف start:designer، backend اصلی، دیتابیس metadata
واقعی و کاتالوگ‌های ثبت‌شده را استفاده می‌کند. هیچ دیتابیس یا seed موقت ایجاد
نمی‌کند. گزارش‌ها و تغییرات دسترسی دائماً ذخیره می‌شوند؛ از دیتابیس عملیاتی
شرکت بدون مجوز تغییر استفاده نکنید، ابتدا backup بگیرید.

پیش‌نیاز: schema گزارش‌ساز مطابق اسکریپت‌های docs/sql، حساب SQL برنامه، GUID
واقعی کاربر ثبت‌کننده، نقش مدیر گزارش‌ساز و سازمانی که به آن دسترسی دارید.
استفاده از مقدار ساختگی یا Guid.Empty مجاز نیست. این حالت نه عضویت واقعی را
از Identity استعلام می‌کند، نه دسترسی جدیدی به فیلدها می‌دهد؛ مالک سیستم
مسئول انتخاب عضویت مجاز است. برای دسترسی به فیلدها از همان صفحه دسترسی فیلدها
و نقش ثبت‌شده استفاده کنید.

## Backend (PowerShell، داخل report-backend)

با مقادیر واقعی خودتان:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DbType = '2'
$env:Report_URL = 'http://127.0.0.1:1006'
$env:Report_GRPCUrl = 'http://127.0.0.1:1007'
$env:ConnectionStrings__ReportSqlServer = 'Server=YOUR_SERVER;Database=ASD_Report;Integrated Security=True;TrustServerCertificate=True'
$env:Report__LocalIdentity__Enabled = 'true'
$env:Report__LocalIdentity__UserGuid = 'YOUR_USER_GUID'
$env:Report__LocalIdentity__RoleGuid = 'YOUR_REPORT_ADMIN_ROLE_GUID'
$env:Report__LocalIdentity__OrgLocationGuid = 'YOUR_ORG_GUID'
$env:Report__LocalIdentity__Password = [System.Net.NetworkCredential]::new('', (Read-Host 'Private local password (at least 16 characters)' -AsSecureString)).Password
dotnet run --project web/web.csproj --no-launch-profile
```

ConnectionString مربوط به دیتابیس metadata گزارش‌ساز است؛ منابع داده را در
قسمت کاتالوگ‌های نرم‌افزار تعریف کنید. رمز خصوصی را در Git یا چت قرار ندهید.
در Visual Studio می‌توانید همان متغیرها را فقط در محیط اجرای محلی تنظیم کنید.
Server/Database را متناسب با SQL واقعی عوض کنید؛ REPORT_TEST_SQL لازم نیست.

## Frontend (PowerShell جدا، داخل report-frontend)

```powershell
npm ci
npm run start:local
```

http://localhost:4200 (دقیقاً localhost، نه 127.0.0.1)؛ نام کاربری local-admin و
رمز خصوصی بالا. فقط یک نقش و سازمان واقعی انتخاب‌شده نمایش داده می‌شود.
ورود از سرور محلی توکن تصادفی ۸ ساعته می‌گیرد. راه‌اندازی دوباره backend
تمام توکن‌های این حالت را باطل می‌کند. ورود جدید توکن قبلی را باطل می‌کند.

فلگ‌های مشاهده و طراحی (کوئری، ترکیب، پارامتر، Pivot، فرمول، چیدمان) فقط در
اجرای محلی و در صورت نبود مقدار صریح فعال می‌شوند؛ تنظیم صریح false رعایت
می‌شود. اگر allowlist طراح از قبل تنظیم نشده باشد، نقش محلی انتخاب‌شده برای
طراحی استفاده می‌شود. در صورت وجود allowlist، نقش واقعی باید در آن باشد.
فیلترهای سازمانی و مجوز فیلدها همچنان برقرارند. چاپ PDF نیاز به provisioning
و فلگ‌های مربوط به چاپ دارد؛ Jobs/Pivot download واقعی و آپلود فونت تا آماده
شدن wiring و Identity واقعی به‌صورت خودکار فعال نمی‌شوند.

## بازگشت به روند اصلی

فرانت را متوقف کنید و از دستور عادی استفاده کنید. در همان PowerShell بک‌اند
`Remove-Item Env:Report__LocalIdentity__Enabled` و
`Remove-Item Env:Report__LocalIdentity__Password` را اجرا کنید. در Production
هیچ آدرس یا تنظیم محلی فعال نشود. اگر Enabled در Production true باشد،
برنامه قبل از باز کردن listener متوقف می‌شود. این حالت فقط درخواست مستقیم
از localhost:4200 به 127.0.0.1:1006 و بدون reverse proxy را قبول می‌کند.
مسیرهای start:mock و start:designer و Mapnaproduction مستقل باقی می‌مانند.
