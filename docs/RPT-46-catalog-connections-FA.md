# RPT-46 — اتصال اختصاصی CustomQuery به تفکیک کاتالوگ

## راه‌اندازی روی نصب موجود (SQL Server)

1. از دیتابیس metadata گزارش‌ساز backup بگیرید. اگر schema قدیمی است ابتدا مطابق
   RPT-45 ارتقا دهید. فایل `docs/sql/RPT-46-catalog-query-connections.sql` را در
   SSMS روی همان metadata اجرا کنید؛ نه Identity و نه دیتابیس منبع گزارش.
   اسکریپت additive و rerunnable است. برای metadata از PostgreSQL اسکریپت جدا
   وجود دارد، اما منبع CustomQuery همچنان SQL Server است.
2. یک کلید رمزنگاری ۳۲ بایتی یک‌بار بسازید و در تنظیمات خصوصی سرویس نگه دارید.
   نمونه PowerShell برای اجرای محلی:
   ```powershell
   $bytes = New-Object byte[] 32
   $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
   $rng.GetBytes($bytes)
   $rng.Dispose()
   $env:Report__CatalogConnections__EncryptionKey = [Convert]::ToBase64String($bytes)
   $env:Report__CatalogConnections__Enabled = 'true'
   ```
   **کلید را در هر اجرا دوباره نسازید.** آن را در secret store یا محیط خصوصی
   سرویس persist و backup کنید؛ از ذخیره در Git یا ارسال کلید خودداری کنید.
   در صورت از دست دادن کلید، رمزهای ذخیره‌شده قابل بازیابی نیستند و باید
   مجدداً با رمز واقعی ثبت شوند.
3. به صورت پیش‌فرض تنها hostname/IP سرور metadata مجاز است. اگر منبع سرور
   دیگری است، فهرست صریح hostهای مجاز را به سرویس بدهید (در صورت تعریف، فهرست
   باید تمام hostهای مورد استفاده را شامل شود):
   ```powershell
   $env:Report__CatalogConnections__AllowedHosts__0 = 'sql-report.company.local'
   $env:Report__CatalogConnections__AllowedHosts__1 = 'sql-other.company.local'
   ```
   از RPT-48: برای نمونه پیش‌فرض محلی `.` یا `(local)`، و برای نمونه نام‌دار
   `.\SQLEXPRESS` یا `sql-report.company.local\REPORTS` وارد کنید. پورت در
   این حالت خودکار است (عدد 1433 در قرارداد قبلی فقط مقدار سازگاری است).
   برای اتصال TCP با پورت مشخص، hostname/IP و پورت واقعی را جداگانه وارد کنید.
   hostname مستقل از instance در allowlist بررسی می‌شود؛ رشته اتصال دلخواه یا
   Integrated Security پذیرفته نیست. TLS اجباری است؛ TrustServerCertificate
   فقط در Development مجاز است. اتصال‌های TCP ذخیره‌شده قبلی تغییر نمی‌کنند.
4. در حالت واقعی Identity، GUID نقش مجاز مدیریت اتصال را تعیین کنید:
   ```powershell
   $env:Report__CatalogConnections__AdminRoles__0 = 'GUID-OF-ACTUAL-ROLE'
   ```
   نقش باید از Identity واقعی و معتبر resolve شود، نه از header دلخواه.
   در پروفایل Development محلی RPT-44، در صورت نبود لیست نقش صریح، تنها همان
   نقش محلی احراز هویت‌شده می‌تواند مدیریت کند. سایر حالت‌های demo/mock
   مجاز نیستند. هیچ دسترسی Identity یا RoleAccess به طور خودکار اضافه نمی‌شود.
5. برای نصب شرکت، چهار API زیر را در policy خصوصی gateway و Api/MenuApi
   منوی موجود مدیریت کاتالوگ به نقش ادمین اختصاص دهید:
   | متد | مسیر |
   |---|---|
   | GET | /Report/SqlDatabase/CustomConnection/Access |
   | GET | /Report/SqlDatabase/CustomConnection/{catalogGuid} |
   | PUT | /Report/SqlDatabase/CustomConnection/{catalogGuid} |
   | POST | /Report/SqlDatabase/CustomConnection/{catalogGuid}/Test |

   در فرانت `catalogConnectionsEnabled: true` را در environment نصب واقعی
   فعال و build کنید. در Local RPT-44 از پیش فعال است. پس از startup بک‌اند
   با تنظیمات فوق، در فرانت `npm run start:local` را اجرا کنید. در ویرایش
   یک دیتابیس ثبت‌شده، پنل اتصال اختصاصی دیده می‌شود. نام اصلی کاتالوگ
   (`SqlDatabase.EnName`) همان نام دقیق دیتابیس مقصد است. سرور، پورت، SQL
   username و password را ثبت و تست کنید. دکمه ذخیره نیز دوباره تست می‌کند.

## رفتار و حدود تغییر

- یک رکورد خصوصی برای هر کاتالوگ؛ رمز AES-256-GCM با binding به مشخصات اتصال،
  بدون بازگرداندن password/ciphertext در API. تغییر مشخصات نیاز به رمز جدید
  دارد؛ رمز خالی برای اتصال موجود و بدون تغییر مشخصات یعنی استفاده از رمز قبلی.
  نسخه رکورد مانع تغییر همزمان بدون اطلاع می‌شود.
- اگر feature flag خاموش باشد، مسیر قبلی دقیقاً برقرار است و جدول جدید
  خوانده نمی‌شود. اگر روشن باشد و رکورد موجود نباشد، همان کلید قدیمی
  `Report:CustomQueryConnections:{catalogGuid}:ConnectionString` استفاده
  می‌شود. رکورد ثبت‌شده اولویت دارد؛ خرابی آن به اتصال دیگری fallback نمی‌شود.
- تست اتصال صرفاً هویت SQL، دیتابیس هدف و عدم وجود مجوزهای گسترده را می‌سنجد.
  حساب SQL باید مجوز SELECT فقط برای اشیای مجاز داشته باشد؛ db_datareader،
  db_owner، sysadmin و مجوز نوشتن پذیرفته نمی‌شوند. هنگام اجرای CustomQuery
  بررسی جدول، ستون، محدودیت سازمان و soft-delete همچنان انجام می‌شود.
- از RPT-48 پیام اتصال برقرار ولی دسترسی گسترده از خطای شبکه/رمز جداست.
  ورود با `sa` ممکن است از نظر SQL موفق باشد ولی تست صلاحیت و ذخیره همچنان
  رد می‌شوند. برای اتصال واقعی، کاربر محدود جداگانه تعریف کنید. مثال دستی
  در SSMS (رمز نمونه را عوض کنید و نام جدول ثبت‌شده خودتان را جایگزین کنید):

  ```sql
  USE [master];
  CREATE LOGIN [report_reader] WITH PASSWORD = 'REPLACE-WITH-A-STRONG-UNIQUE-PASSWORD';
  USE [MadaniDb];
  CREATE USER [report_reader] FOR LOGIN [report_reader];
  GRANT SELECT ON OBJECT::[dbo].[YourRegisteredTable] TO [report_reader];
  ```

  برای هر جدول مجاز `GRANT SELECT ON OBJECT` را جدا اجرا کنید؛ نقش‌های کلی
  دیتابیس به این کاربر ندهید. اگر Login/User از قبل وجود دارد، دوباره ایجاد نکنید.
- مسیرهای CustomQuery شامل metadata/preview/lookup/export از resolver مشترک
  استفاده می‌کنند. این تغییر اتصال Dapper قدیمی (از جمله مدیریت/inspect
  منابع قدیمی و گزارش Legacy) را عوض نمی‌کند. برای ثبت metadata منبع روی
  سرور راه‌دور نیز مسیرهای قدیمی ممکن است به توسعه جداگانه نیاز داشته باشند.
- برای بازگشت موقت به رفتار قبلی feature را خاموش کنید؛ جدول و داده‌های
  رمزنگاری‌شده حذف نمی‌شوند. در این حالت فقط اتصال‌های config قدیمی قابل استفاده‌اند.
