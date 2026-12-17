# RPT-28 — نقشه راه توسعه نسل دوم گزارش‌ساز (Report Designer V2)

- تاریخ: 2026-12-13
- وضعیت: Proposed / آماده بازبینی؛ هیچ مرحله پیاده‌سازی این سند هنوز انجام نشده است.
- دامنه: report-backend (.NET / SQL Server) و report-frontend (Angular / PrimeNG)
- نسخه مبنا: آخرین PR ادغام‌شده backend RPT-25 و frontend RPT-27؛ قبل از شروع پیاده‌سازی، HEAD و قراردادهای واقعی دوباره بررسی شوند.
- مرجع نیازمندی: گفتگوهای طراحی گزارش و فایل نمونه اسکن‌شده 39 صفحه‌ای rep (1).pdf. فایل خصوصی در Git کپی نمی‌شود.
- این سند در هر دو مخزن یکسان است؛ تغییرات Roadmap باید هم‌زمان در هر دو به‌روز شوند. جزئیات هر مرحله در سند مستقل RPT-NN ثبت شوند.

## 1. هدف و دامنه
تبدیل Query Designer موجود به Report Builder قابل استفاده برای کاربران عادی و حرفه‌ای، با حفظ مسیر ساخت گزارش ساده و بدون نیاز به ساخت View جدید برای هر نیاز پیچیده. چهار معیار هم‌سطح: عملکرد (Functionality)، سهولت (Usability)، کشف‌پذیری و دسترسی سریع به امکانات (Discoverability)، امنیت و پایداری (Reliability). سبز بودن CI به‌تنهایی کافی نیست.

از RPT-25 موجود: compiler توابع whitelist، transformations تایپ‌دار روی خروجی/گروه‌بندی/فیلتر ثابت و runtime/lookup/روابط/CASE/formula، محدودیت‌های منابع و فیلدها و سازگاری JSON. از RPT-26/27: DropdownComponent مشترک، رفتار legacy و controlled، اصلاح RTL در grid. این قابلیت‌ها مبنا هستند نه موارد بازنویسی. مستندات مرجع: backend docs/RPT-25-advanced-expressions.md و frontend docs/RPT-27-dropdown-layout.md. قراردادهای واقعی و صحت IsDeleted/OrgLocation، خروجی‌ها و وضعیت تست‌ها در RPT-29 با سورس بررسی شوند؛ این سند ادعای اجرای مجدد تست ندارد.

## 2. اصول غیرقابل مصالحه
- گزارش‌های موجود بدون مهاجرت اجباری در UI و بدون تغییر معنای SQL اجرا، ویرایش و export شوند. تغییرات افزایشی و versioned؛ migration فقط با برنامه rollback و تست داده قدیمی. تغییر default row limit گزارش‌ها ممنوع؛ سقف Preview جدا و شفاف است.
- کنترل دسترسی با RoleId از Identity خارجی، allowlist منابع/فیلدها، OrgLocation و IsDeleted در همه مسیرها: inspect، lookup، preview، execute، export، aggregation، relation، dataset و query. عدم افشای فیلد ممنوع در sort/filter/group/CASE/formula یا از طریق خطا. هیچ checkbox قابل تغییر توسط طراح برای خاموش کردن سیاست اجباری وجود ندارد.
- نام فنی schema/table/column و SQL از کاربر نهایی و طراح عادی پنهان؛ label معنایی و توضیح قابل فهم. فقط نقش دارای مجوز تخصصی SQL می‌تواند متن و metadata فنی را ببیند.
- در frontend استفاده مجدد از DropdownComponent، DateInputComponent شمسی (در صورت وجود در این پروژه، بررسی و تطبیق قرارداد)، shared components، p-panel و الگوهای موجود. حفظ tree-select، multi-select و remote lookup؛ جایگزینی کورکورانه ممنوع.
- توسعه تدریجی با PR کوچک، تست regression و migration در صورت نیاز. API مشترک و قابلیت جدید پشت capability/feature flag تا انتشار هماهنگ؛ client قدیمی نباید سند جدید ناسازگار را بازنویسی کند.

## 3. معماری هدف (مفهومی)
Data Source Catalog (Table | View | Custom SQL) -> Metadata & Authorization -> Query Designer / Parameter Designer -> Dataset Engine -> Layout & Expression Engine -> Preview / Grid / PDF / Excel / CSV.
تفکیک تعریف Report، DataSource، Dataset، ParameterDefinition، ParameterValueSource، ParameterPresentation، ParameterBinding و LayoutDocument. نام‌های مذکور قرارداد پیشنهادی‌اند؛ Entity و API واقعی پس از بررسی معماری موجود انتخاب شوند. ID معنایی پایدار، typed metadata، نسخه قرارداد و reference معتبر؛ اتصال با label یا رشته نام خام انجام نشود. Report قدیمی معادل یک Dataset و layout پیش‌فرض قابل نمایش باشد؛ تبدیل به حالت پیشرفته opt-in و غیرمخرب.

## 4. مراحل و وابستگی‌ها
| ID | اولویت | خروجی قابل پذیرش | وابستگی | دامنه |
|---|---|---|---|---|
| RPT-29 | P0 | Baseline و معیار UX/Regression و نمونه داده مصنوعی | RPT-28 | هر دو |
| RPT-30 | P0 | Unified Source Contract و امنیت/سازگاری | 29 | هر دو |
| RPT-31 | P0 | Custom SQL source: تعریف، inspect و اجرا | 30 | هر دو |
| RPT-32 | P0 | SQL composability، نسخه‌بندی و join/filter | 31 | هر دو |
| RPT-33 | P0 | Parameter Designer: binding و کنترل‌ها | 30–32 | هر دو |
| RPT-34 | P0 | Lookup پویا/دستی، cascading و FK suggestions | 33 | هر دو |
| RPT-35 | P1 | چند Dataset و اجرای هماهنگ | 32–34 | هر دو |
| RPT-36 | P1 | سربرگ چندسطحی، footer و merge | 35 | هر دو |
| RPT-37 | P1 | Pivot / Cross-tab | 35–36 | هر دو |
| RPT-38 | P1 | Expression engine و قالب‌بندی شرطی | 35–37 | هر دو |
| RPT-39 | P1 | Layout Designer و حالت طراحی سریع/پیشرفته | 36–38 | هر دو |
| RPT-40 | P1 | چاپ و export قالب‌محور | 39 | هر دو |
| RPT-41 | P2 | الگوهای پذیرش مبتنی بر PDF | 34–40 | هر دو |
| RPT-42 | P2 | E2E، کارایی، UX و rollout | 41 | هر دو |

P0 زیرساخت ضروری، P1 قابلیت تولید گزارش پیچیده، P2 اعتبارسنجی و تحویل. UX و امنیت از RPT-29 در تمام مراحل اجرا می‌شوند، نه فقط RPT-42. اگر مرحله‌ای بزرگ شد به PRهای a/b/c تفکیک شود؛ جابه‌جایی ترتیب فقط با ثبت دلیل و وابستگی. هیچ مرحله‌ای خودکار به معنی تکمیل تمام گزارش‌های نمونه نیست.

### RPT-29 — Baseline و قرارداد توسعه
- [ ] Inventory مدل‌ها، migrations، endpoints، compiler، source/role policies، designer و shared controls، docs و CI هر دو مخزن. ثبت HEAD و نسخه‌های واقعی.
- [ ] ثبت سناریوهای golden فعلی: یک جدول، View، join چند منبع، related TOP/order، فیلترهای ثابت/runtime و lookup، transformations، CASE، formula، aggregate/group، نمودار و خروجی‌های موجود، تغییر عنوان و مجوزها.
- [ ] Snapshot payload/SQL/result و تست SQL Server واقعی با fixture ساختگی؛ بررسی داده‌های حذف‌شده و سازمان دیگر. ثبت baseline کارایی، تعداد کلیک و زمان اجرای سناریوهای UI و RTL/dark/light.
- [ ] تعریف نمونه‌های PDF به‌عنوان acceptance cases با داده مصنوعی؛ نه انتشار تصویر، اطلاعات سازمانی یا داده واقعی در Git.
- Gate: baseline قابل تکرار، ماتریس API و UX، موارد نامعلوم مستند، CI و بررسی دستی. هر رگرسیون موجود جداگانه ثبت شود.

### RPT-30 — Unified Data Source
- [ ] قرارداد semantic source ID و source kind برای Table/View/Query؛ metadata شامل field ID، نوع، nullable، label، lineage/availability در صورت قابل اثبات بودن، و capabilities.
- [ ] adapter منابع قدیمی و inspect مشترک؛ عدم انتخاب پیش‌فرض تمام فیلدها؛ ثبت label و allowlist؛ تغییرات JSON اختیاری و versioned.
- [ ] تست authorization و عدم نشت metadata، schema drift، backward compatibility و API. طراح عادی منابع را با عنوان و جستجو انتخاب کند.

### RPT-31 — Custom SQL Query
- [ ] مجوزهای مستقل ایجاد/ویرایش/انتشار/استفاده از query؛ Query اشتراکی قابل reuse و Inline مختص report/dataset. انتشار نسخه تاییدشده؛ ویرایش draft روی گزارش published اثر نگذارد. گزارش به نسخه مشخص pin شود.
- [ ] SQL Editor با syntax highlighting، شماره خط، autocomplete محدود به منابع مجاز، نمایش خطای امن، بررسی، inspect، preview محدود و قابل لغو؛ سمت سرور authority است. SQL Editor در قسمت admin/advanced، نه UI عادی.
- [ ] Parse ساختاری T-SQL (انتخاب parser و نسخه در مرحله اجرا؛ regex کافی نیست)، بررسی تمام scopeها و وابستگی‌ها؛ یک result set با نام ستون یکتا و نوع قابل تشخیص؛ پارامتر typed و bind واقعی، بدون interpolation. پارامتر سیستمی از context معتبر سرور و غیرقابل override.
- [ ] اتصال SQL با حساب محدود read-only و فقط اشیای مجاز؛ deny write/DDL/DML/EXEC/SELECT INTO، multi-statement، dynamic SQL، linked server/cross-db، external/ad hoc access و عملیات ناامن. عدم پذیرش قابلیت ناشناخته یا غیرقابل تحلیل. محدودیت زمان/حجم Preview/concurrency و audit امن؛ credential یا مقادیر حساس در log ذخیره نشود.
- [ ] تضمین سیاست row/field قبل از aggregation با secure source views/RLS یا بازنویسی اثبات‌پذیر و بررسی lineage؛ انتخاب روش در RPT-30/31. صرف SELECT-only یا افزودن WHERE به انتهای query کافی نیست. Query که سیاست‌های اجباری آن قابل اثبات نیست reject شود؛ حساب read-only به تنهایی کافی نیست. دسترسی مستقیم به جداول خام ممنوع اگر سیاست را دور می‌زند. حالت privilege متفاوت فقط با سیاست صریح و تایید جداگانه، خارج از MVP.
- Gate: inspect و preview و execute واقعی؛ تست منفی bypass با CTE/subquery/UNION/alias/aggregate، ورودی injection، داده tenant/org دیگر، فیلد ممنوع و soft delete. هر syntax پشتیبانی‌نشده خطای واضح بدهد.

### RPT-32 — ترکیب SQL Source و Designer
- [ ] Query منتشرشده مانند Table/View قابل انتخاب با label و فیلد معنایی باشد. join، filter، projection، group، transformations، CASE/formula روی خروجی در حد قابلیت تأییدشده.
- [ ] تفکیک composable و standalone: query مناسب derived table یا rewrite معتبر قابل join؛ CTE/ORDER BY و شکل‌های خاص فقط پس از اثبات امکان ترکیب، در غیر این صورت dataset مستقل. هیچ wrapping کورکورانه یا تغییر semantics.
- [ ] نسخه‌بندی metadata، dependency graph و invalidation؛ تغییر alias/type/deletion هشدار و migration صریح؛ گزارش published قدیمی سالم بماند. تست equivalence و security روی joinها و عملیات بیرونی.

### RPT-33 — Parameter Designer
- [ ] مدل مستقل تعریف (key/type/required/default)، presentation (label/control/order/group/help/visibility)، value source و binding.
- [ ] یک پارامتر به یک یا چند ستون/عبارت تایپ‌دار یا نام پارامتر SQL در چند Dataset قابل اتصال باشد؛ تعریف operator سازگار (=، IN، range، comparison و ...)، null/empty/all semantics واضح. پارامتر بدون binding فقط در صورت کاربرد layout/lookup معتبر.
- [ ] ایجاد پارامتر از روی ستون، filter editor یا SQL metadata؛ context menu و inline edit، نمایش binding و live preview کنترل. نوع Text/Number/Boolean/Date شمسی/Range/SingleSelect/MultiSelect، default ثابت/سیستمی، hidden/read-only، required و conditional visibility. نمایش شرطی اعتبارسنجی سرور را دور نزند.
- [ ] نگاشت runtime filters قبلی بدون تغییر رفتار؛ reuse typed transformation compiler، پارامتر SQL با نوع/طول/precision سازگار؛ IN به پارامترهای امن یا روش ساختاریافته، نه concat. مقدار مخفی سیستمی از client پذیرفته نشود.
- Gate: ساخت پارامتر ساده از ستون بدون خروج از designer؛ تست type، invalid/default، تاریخ شمسی و گزارش قدیمی.

### RPT-34 — Parameter Value Source / Lookup
- [ ] حالت Input آزاد، Manual (زوج label/value typed، add/edit/reorder/delete و paste گروهی)، Column Distinct (مقادیر یکتای ستون انتخابی)، Table/View/Custom SQL/Lookup Dataset و System. هنگام انتخاب ستون اگر منبع ثبت‌شده و مجاز موجود است پیشنهاد binding داده؛ اگر داده ندارد manual یا input آزاد.
- [ ] ValueField و DisplayField جدا؛ منبع گزینه‌ها مستقل از ستون مقصد. امکان نمایش یک یا چند فیلد label، sort/search، حذف تکراری، default، انتخاب خودکار تک گزینه در صورت فعال بودن، remote pagination برای حجم زیاد. lookup فقط از منابع مجاز و امن؛ عدم نشت داده با COUNT یا distinct.
- [ ] پیشنهاد خودکار FK/registered relation: انتخاب ProvinceId -> منبع استان‌ها -> Id/Name؛ در نبود relation انتخاب دستی. امکان lookup از همان ستون یا منبع متفاوت. پیشنهاد قابل اصلاح، ذخیره پس از تایید.
- [ ] Cascading parameters مثل استان -> شهرستان -> پروژه؛ parent binding به ستون یا SQL پارامتر منبع فرزند، DAG و cycle detection، refresh/cancel درخواست stale، پاک کردن انتخاب نامعتبر؛ حالت parent خالی و خطای lookup روشن.
- [ ] server-side validation برای گزینه‌های دستی و داینامیک، multi-selection و org/role; cache scoped به security context و parent values و نسخه، نه cache مشترک نشت‌دهنده. عدم نمایش داده بدون مجوز حتی در preview designer.
- Gate: سناریوی کامل dropdown با داده جدول، distinct، manual و query؛ parent change، RTL، جستجو و حجم زیاد، مقادیر forged و ممنوع. UI کاربر نهایی فقط labelها را ببیند.

### RPT-35 — Multiple Datasets
- [ ] Dataset با ID/label، query definition یا reference، parameter mapping، metadata، sort/aggregation و execution status. گزارش legacy به dataset پیش‌فرض نگاشت شود.
- [ ] اجرای مستقل یا وابستگی صریح DAG با timeout/cancellation، بودجه مشترک و سیاست consistent snapshot در صورت نیاز؛ خطا قابل انتساب به dataset. انتخاب داده در preview و استفاده در چند widget.
- Gate: یک پارامتر روی دو dataset با ستون متفاوت، دو query مستقل در یک گزارش، منع دسترسی و جلوگیری از cache leak.

### RPT-36 — Table Designer
- [ ] درخت header چندسطحی با leaf field binding، افزودن گروه ستون با انتخاب و یک اقدام؛ merge/split افقی و عمودی معتبر با کنترل overlap و مرزهای data row. مرتب‌سازی با drag، resize، row/column insert/delete، alignment، width، تکرار header.
- [ ] Footer: Sum/Count/Avg/Min/Max و درصد با تعریف scope (dataset/group/visible rows) و denominator، zero/null handling، جمع کل مستقل از pagination. ویرایش inline عنوان و contextual toolbar.
- Gate: بازسازی ساختاری صفحات 2 و 6 PDF با داده فرضی، سربرگ چندسطحی، جمع کل و نسبت مغایرت؛ همخوانی preview و export موجود در حد قرارداد مشخص.

### RPT-37 — Pivot / Cross-tab
- [ ] Row dimensions، column dimensions، measures و aggregate، چند سطح و totals/subtotals، ordered dynamic categories و fixed categories، missing/null values، محدودیت cardinality شفاف و error قابل فهم.
- [ ] طراح drag/drop فیلدها به محور و مقدار، preview فوری با sample. authorization قبل از pivot و grouping؛ aggregate نسبت به داده خام صحیح، نه جمع درصدها.
- Gate: گروه پروژه x نوع آزمایش با تعداد و خارج از مشخصات، category خالی/جدید و جمع‌های معتبر. صفحات 2–7 نمونه مفهومی هستند و الزام pivot بودن همه آنها قطعی نیست.

### RPT-38 — Expressions & Conditional Formatting
- [ ] reuse compiler فعلی برای expressions SQL؛ موتور جداگانه typed/sandboxed برای layout expressions و محاسبات بین field/parameter/aggregate/cell reference پایدار. بدون eval یا arbitrary script؛ dependency graph، cycle detection، null/div0، precision/rounding مشخص.
- [ ] فرمول‌ساز بصری، catalog توابع با جستجو و مثال، error inline، preview مقدار، conditional style روی سلول/ردیف، نمایش null و درصد. معیارهای تخصصی آزمایشگاهی از صاحب فرآیند تایید شوند.
- Gate: درصد وزنی کل = sum(failed)/sum(total)*100، denominator صفر، فرمول حلقوی، field forbidden و تست دقت. قوانین تخصصی را از حدس استخراج نکنید.

### RPT-39 — Visual Layout Designer
- [ ] دو حالت Quick و Advanced با موتور مشترک؛ Quick فعلی بدون اجبار به تنظیم layout؛ تبدیل اختیاری و قابل بازگشت بدون از دست دادن query.
- [ ] Canvas چاپی RTL، palette اجزا، dataset/field explorer جستجوشونده، property inspector contextual، toolbar کنار selection. افزودن text، table، pivot، chart، image/logo، line، spacer، header/footer، signature placeholder و page break؛ اتصال فیلد یا پارامتر با drag/drop یا انتخاب accessible.
- [ ] معماری layout ترکیبی flow/section/band و positioning محدود برای دقت چاپ؛ جدول رشدپذیر نباید روی محتوای بعدی بیفتد. grid snapping، resize، reorder، duplicate، keyboard actions، undo/redo، zoom، live sample preview، autosave draft با کنترل version conflict. ساخت چند جدول با dataset مستقل و section تکرارشونده.
- [ ] انتخاب paper size (A4/A3/custom)، orientation، margins، RTL/font/number/date formats. state جدا از query. schema versioned؛ asset فقط از سرویس/منبع امن.
- Gate: ساخت صفحه چندجدولی شبیه صفحات 34–39 بدون SQL برای کاربر عادی، عدم overlap، حفظ report قبلی و تست responsive desktop.

### RPT-40 — Rendering / Print / Export
- [ ] renderer مشترک یا intermediate model با semantics ثابت؛ HTML preview و PDF با فارسی/RTL و فونت مناسب، pagination و تکرار header/footer، شماره صفحات و جلوگیری از split نامناسب. داده/فرمول مشترک و یک execution snapshot در خروجی‌های همزمان.
- [ ] Excel: typed cells، merges/styles/widths و sheet strategy، محافظت از spreadsheet formula injection. CSV: خروجی tabular dataset منتخب، بدون ادعای حفظ layout یا merge؛ Excel/PDF legacy همچنان فعال. PDF و Excel با معیار تطبیق معنایی، نه الزام pixel-identical در همه فرمت‌ها.
- [ ] export حجیم stream/job با progress/cancel در صورت نیاز واقعی، authorization مجدد، TTL و audit، کنترل منابع و جلوگیری از remote asset fetch ناامن.
- Gate: فایل واقعی PDF/Excel باز شود؛ RTL، جمع، ستون/سطر و صفحه‌شکنی، dataset انتخابی، security و legacy export.

### RPT-41 — Reference Report Acceptance
- [ ] گروه A (ص 1–7): آمار پروژه‌ها، ستون‌های گروهی، تعداد و خارج از مشخصات، جمع و درصد؛ ص 6 نمونه ساده برای quick acceptance.
- [ ] گروه B (ص 8–17): جدول بر اساس نام و نام خانوادگی، سربرگ‌های چندسطحی و جداول عریض.
- [ ] گروه C (ص 18–29): فرم انتخاب پارامترها و فیلترها؛ صفحه 30 نمونه محیط نرم‌افزاری، نه الزام ساخت یک گزارش جداگانه.
- [ ] گروه D (ص 31–39): فرم‌های تخصصی آزمایشگاهی؛ از جمله تراکم آسفالت، ارزش ماسه‌ای، حدود اتربرگ، دانه‌بندی و چند جدول مستقل.
- [ ] انتخاب حداقل یک نمونه از هر گروه، پوشش همه الگوهای ساختاری و ماتریس mapping هر 39 صفحه. سپس ساخت قالب‌های باقی‌مانده براساس schema و فرمول تاییدشده. تعداد گزارش واقعی لزوماً 39 نیست.
- محدودیت: فایل اسکن‌شده، برخی عنوان‌ها و فرم‌ها خوانا نیستند؛ برای تطبیق نهایی، فایل اصلی Excel/فرم باکیفیت، schema داده و تعریف دقیق محاسبات لازم است. هیچ فرمول یا فیلد مبهمی hardcode نشود؛ missing-data/unknown در ماتریس ثبت شود.

### RPT-42 — Release & Quality
- [ ] full regression، SQL Server integration، مرور امنیت، E2E واقعی Angular/API، performance و تست کاربر. baseline قبل/بعد و سناریوهای invalid، permission، data drift و concurrent edit.
- [ ] rollout تدریجی، backup و rollback، compatibility بین نسخه‌های frontend/backend، راهنمای designer/admin/user با نمونه سریع، changelog و release checklist.
- Gate: exact-head CI هر دو، review انسانی UX، تایید نمونه‌ها و مجوزها. مورد حل‌نشده blocker تحویل باشد یا scope صریحاً deferred و تایید شود.

## 5. استاندارد UI/UX برای تمام PRها
- ابزار وابسته به عنصر در همان محل: روی ستون -> ایجاد فیلتر/پارامتر/فرمول/گروه؛ روی رابطه -> edit/remove/condition؛ روی header -> merge/group؛ روی footer -> aggregate. مسیر قدیمی قابل استفاده تا جایگزین تایید شود.
- Progressive disclosure: حالت سریع و پیشرفته؛ پیش‌فرض معقول، عدم اجبار به تنظیمات غیرمرتبط. ابزارهای پرتکرار یک‌کلیک یا drag/drop؛ ابزارهای پیشرفته در inspector/overlay، نه modalهای تو در تو.
- labels معنایی، tooltip/help کوتاه، search در source/field/option، empty/loading/error states، feedback بعد از action، confirm حذف مخرب، حفظ draft در navigation و cancellation.
- live preview برای تغییر layout؛ اجرای query با debounce یا دکمه اجرای مشخص برای هزینه زیاد؛ درخواست قابل لغو و نتیجه stale علامت‌گذاری شود. preview sample مشخص باشد.
- RTL واقعی، dark/light در صورت وجود theme، عدم clipping/wrapping نادرست، focus قابل مشاهده، navigation با keyboard و جایگزین drag/drop، contrast و accessible label. UI در desktop اولویت designer است؛ viewport کوچک باید خوانا و قابل استفاده بماند.
- اهداف اولیه UX (اندازه‌گیری در RPT-29، نه ادعای فعلی): گزارش ساده در کمتر از 60 ثانیه توسط کاربر آشنا، افزودن ستون در یک اقدام، ایجاد join با drag/drop یا جایگزین keyboard، merge پس از selection در یک اقدام، ابزار زمینه‌ای بدون خروج از محیط و undo یک اقدام. تست سناریو با زمان، تعداد تعامل، خطا و مسیر کشف ابزار؛ اهداف بر مبنای baseline بازبینی شوند.
- تعریف Done برای UI: screenshot و بررسی دستی مسیر معمول و حالت خطا، RTL/dark/light، تست browser geometry (از جمله RPT-27)، داده واقعی آزمایشی، keyboard و عدم افشای جزئیات فنی.

## 6. روند اجرا و PR
1. مستند مرحله قبل از کد: دامنه، acceptance criteria، فایل‌های تحت تاثیر، contract، migration/rollback، سناریوهای UI و امنیت.
2. تست regression قبل از تغییر؛ PRهای backend/frontend کوچک و لینک متقابل، قرارداد versioned. فقط مرحله فعال، بدون refactor نامرتبط.
3. Build/lint/unit و integration در CI موجود، SQL Server fixture و E2E browser برای رفتار قابل مشاهده. بررسی exact head و گزارش صریح تست‌های انجام‌نشده. سبز بودن CI بدون review diff و UX کافی نیست.
4. پس از بررسی و CI سبز و هماهنگی دو طرف، merge طبق روند پروژه؛ سپس سند و changelog با PR/commit و وضعیت واقعی به‌روز شود. عدم ادعای merge یا موفقیت تست قبل از تایید.
5. شروع مرحله بعد فقط پس از gate قبلی؛ موارد فرعی در backlog ثبت شوند.

## 7. تصمیمات باز
- انتخاب parser T-SQL و روش enforce سیاست‌ها روی SQL دلخواه؛ باید قبل از انتشار قابلیت حل شود.
- انتخاب renderer PDF/Excel، schema layout و کتابخانه drag/drop پس از بررسی نسخه و license، عملکرد و RTL؛ هیچ dependency جدیدی در RPT-28 اضافه نمی‌شود.
- تعریف دقیق فرمول‌های آزمایشگاهی و منابع داده واقعی با صاحب فرآیند؛ نمونه‌ها فعلاً ساختاری هستند.
- سیاست تغییر نسخه shared query و migration گزارش‌های منتشرشده؛ پیش‌فرض پیشنهادی pin نسخه است.
- وضعیت فعلی migrationها، DateInputComponent و جزئیات exportها در RPT-29 از سورس تایید شوند.

## 8. وضعیت
- RPT-28: سند پیشنهادی آماده بازبینی؛ فقط docs.
- RPT-29 تا RPT-40: مراحل پیاده‌سازی و پذیرش فنی مرحله‌ای در main؛ جزئیات هر PR و محدودیت‌ها در مستندات همان مرحله.
- RPT-41: پذیرش ساختاری مصنوعی و ماتریس 39 صفحه (backend #194 و frontend #106) ادغام شد؛ قالب‌های واقعی و منطق تخصصی تأیید نشده‌اند.
- RPT-42: آماده‌سازی کاندید تحویل و سخت‌سازی میزبان؛ مستند RPT-42-release-readiness.md مرجع وضعیت و gateهای باز است. تأیید production تا قرارداد Identity، پذیرش دستی محیط مقصد و CI این مرحله انجام نشده است.
