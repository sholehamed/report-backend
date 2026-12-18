# ارتقای دیتابیس قدیمی SQL Server گزارش‌ساز و رفع خطای EF design-time

دستورات EF Core برای ایجاد DbContext نباید میزبان Kestrel/gRPC، تنظیمات
Identity یا سرویس‌های audit را اجرا کنند. Factory مخصوص tooling در web اضافه
شده؛ مسیر DI و اجرای عادی تغییر نکرده است. مهاجرت‌های فعلی Infrastructure/SQLServer
متعلق به سال 2025 هستند و snapshot آن‌ها شامل توسعه‌های SQL بعدی نیست.

## دیتابیس موجود — روش پیشنهادی

ابتدا Backup و تست روی Restore جداگانه بگیرید. در SSMS دیتابیس metadata واقعی
گزارش‌ساز (پیش‌فرض ASD_Report) را انتخاب کنید؛ نه Identity یا دیتابیس منبع گزارش.

فایل docs/sql/RPT-45-upgrade-existing-report.sql را باز کنید:
- @ExpectedDatabase باید دقیقاً نام دیتابیس موردنظر باشد.
- @Apply=0 (پیش‌فرض): فهرست جدول‌های قدیمی و جدید بدون تغییر.
- پس از بررسی، @Apply=1: تمام اسکریپت‌های additive قبلی از RPT-04 تا RPT-36E6b
  اجرا می‌شوند. اشیای موجود با شرط وجود بررسی می‌شوند؛ وجود schema ناسازگار
  یا duplicate grant باعث خطا می‌شود. هیچ داده‌ای به‌طور خودکار حذف یا بازنویسی
  نمی‌شود. در صورت خطا تراکنش rollback می‌شود.
- جدول‌های قدیمی اولیه باید از قبل وجود داشته باشند (از جمله ReportCategory).
  اگر غایب‌اند، ابتدا ساختار نصب قدیمی را بررسی کنید؛ این اسکریپت نصب از صفر نیست.

این مسیر Snapshot یا __EFMigrationsHistory را تغییر نمی‌دهد. برای برگشت به
مدیریت کامل schema از طریق EF، ابتدا schema واقعی و snapshot را با حساسیت
بررسی و baseline هماهنگ کنید. ساخت migration جدید از snapshot قدیمی و اجرای
مستقیم Update-Database روی دیتابیس دارای تغییرات دستی اشتباه است. حتی
اسکریپت idempotent مربوط به migrations صرفاً history EF را مبنا قرار می‌دهد،
نه وجود واقعی هر ستون/جدول. هیچ migration اولیه را حذف یا history را جعل نکنید.

## فقط برای design-time (نه اجرای ارتقا)

در PowerShell از ریشه report-backend:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DbType = '2'
$env:ConnectionStrings__ReportSqlServer = 'Server=YOUR_SERVER;Database=ASD_Report;Integrated Security=True;TrustServerCertificate=True'
dotnet ef dbcontext info --project Infrastructure/Infrastructure.csproj --startup-project web/web.csproj --context ApplicationDbContext
dotnet ef migrations list --project Infrastructure/Infrastructure.csproj --startup-project web/web.csproj --context ApplicationDbContext --no-connect
```

EF 9 tooling نصب باشد. ConnectionString را از محیط خصوصی تنظیم کنید، یا
web/appsettings.Development.json (با محیط Development)؛ از ثبت secret در Git
خودداری کنید. Factory برای migration فعلی فقط DbType=2 را می‌پذیرد، چون تنها
snapshot موجود SQL Server است؛ اجرای PostgreSQL تغییر نکرده و برای scaffolding
PostgreSQL به migration assembly/snapshot جدا نیاز داریم.

در Package Manager Console اگر Startup Project=web است، دستور امن بررسی:
```powershell
Get-DbContext -Project Infrastructure -StartupProject web -Context ApplicationDbContext
```

برای scaffolding صرفاً بعد از تصمیم‌گیری درباره baseline (روی branch جداگانه):
```powershell
Add-Migration PendingReportSchema -Project Infrastructure -StartupProject web -Context ApplicationDbContext -OutputDir SQLServer
```

فایل Up/Down حاصل را بررسی کنید و تا پیش از baseline صحیح روی DB موجود اعمال
نکنید. این PR عمداً migration جدید یا تغییر تاریخچه ایجاد نمی‌کند.
