# RPT-29A — Baseline و معیارهای پذیرش گزارش‌ساز

وضعیت: مرحله اول RPT-29، inventory و regression guard. RPT-29 تا تکمیل RPT-29B (آزمون یکپارچه واقعی و اندازه‌گیری UX) باز می‌ماند. هیچ تغییر production code، migration یا dependency در این PR.

## مبنای قابل بازتولید
- Backend main پس از RPT-28: 34fa7510a0d6d3f3d9b9e5edf2be978d6c69d2d5؛ frontend main: b31cd82a9fe4faf523ccdbdac0e75e6be4f2ffb5.
- RPT-28 backend PR #25 workflow 49092519047: Release build و 95/95 xUnit net9.0، صفر skip/fail، SQL Server 2022 container با REPORT_TEST_SQL.
- RPT-28 frontend PR #25 workflow 49092521074: npm ci، build:mock و 70/70 ChromeHeadless در 15 spec، صفر fail. Angular ^19.0.0، PrimeNG ^19.0.8، TypeScript ~5.6.2 طبق package.json.
- این شمارش از job logs است؛ 165 تست مجموع دو suite، نه 165 E2E. زمان گزارش‌شده suite بک‌اند 5s، frontend حدود 0.5s، معیار latency کاربر نیست.

## Inventory تاییدشده با سورس
| بخش | قرارداد فعلی / فایل |
|---|---|
| Source | Domain/Entities/Table.cs: SqlDatabaseGUID, Schema, EnName, KeyName, CategoryGUID و چهار property تنظیم policy. SqlSourceMetadata.cs از sys.objects فقط U/V و sys.columns metadata می‌خواند، نام را quote می‌کند. |
| Report | Domain/Entities/Report.cs: TargetTableGUID, OutputColumnsJson, ChartsJson, FilterDesignJson, DesignerSettingsJson؛ ReportTables. |
| Security | ReportFieldPolicy.cs: AllowedFields, VisibleReportFields, RequireSource/Field/ReportField, ValidateReport. SourceSystemFilters.cs: nullable flags، automatic، explicit column و disable؛ type check bit/GUID و alias-bound predicates. |
| Existing parameters | ReportFilterSql.cs: FilterDocument/RuntimeFilter/RuntimeValue؛ options دستی و LookupLabelFieldGuid، control و operator و typed transformations. values رشته‌ای روی wire، parse سمت سرور؛ date ISO Gregorian. |
| Frontend | create-report/filters/report-filter.service.ts و runtime-filter-panel.component.html؛ DropdownComponent controlled، dynamic lookup مستقل، multi checkbox؛ native date input و نه Jalali در پنل فعلی. |
| Rendering | ReportEndpoints.cs: Preview، Charts، Export، ExportPdfData. report-export.service.ts: xlsx/csv blob، PDF data برای renderer فرانت؛ report-pdf.ts و RTL test موجود. |
| CI | .github/workflows/report-engine.yml؛ frontend .github/workflows/rpt-00-mock.yml و tsconfig.mock.spec.json. |
| Schema | فایل‌های SQL قبلی در docs/sql از جمله RPT-17-source-system-filters.sql (مسیر از PR history؛ وضعیت اجرای migration روی DB واقعی تایید نشده). |

### API regression map
Table: InspectSource، DesignerSources/{SqlDatabaseGUID}، Create/Update.
Report: CreateFromDesigner، Designer/Catalogs، Designer/Sources، Designer/Output، Designer/RelationFields، Designer/Relations، Designer/RelatedSelection، Designer/Settings، Designer/Paths، Designer/Filters، OutputColumns، Preview، Charts، ChartDesign، Filters/{reportGuid}/{filterGuid}/Options، Export، ExportPdfData، GetQueryResult.
مسیر دقیق و HTTP verb در web/Endpoints/ReportEndpoints.cs و TableEndpoints.cs. قرارداد موجود حذف یا rename نشود. client جدید به source ID معنایی تکیه کند.

## تست‌های فعلی و افزوده
- RegressionReviewTests.JoinedConditionalReportKeepsGridChartExportAndLookupConsistent: SQL واقعی، داده سازمان دیگر و soft delete، LEFT JOIN، شرط، گروه‌بندی، paging/chart/export/lookup؛ این fixture compiler-level است، نه HTTP واقعی.
- SourceSystemFiltersTests: auto/custom/disabled و fail-closed missing/wrong type، fixture LEFT JOIN. توجه: قابلیت disable در RPT-17 فعلی intentional است؛ برای Custom SQL سیاست اجباری نباید توسط designer bypass شود. بررسی admin authorization و کاربرد disable در RPT-29B/30؛ legacy semantics بدون تصمیم صریح عوض نشود.
- Frontend report-filter.spec و report-preview.spec و report-export.spec: HTTP mocked، payload، cancellation، paging و render واقعی PDF در Chrome. Dropdown regression geometry و diagram tests موجود.
- RPT-29A backend: golden runtime date range (آخر روز شامل، نیمه شب بعد خارج)، manual zero، OrgLocation و IsDeleted، SQL پارامتری روی fixture ساختگی؛ test CI نباید بدون SQL موفق تلقی شود.
- RPT-29A frontend: golden snapshot یکسان فیلترهای manual zero و date range روی Preview/Charts/XLSX/CSV/PDF؛ بدون paging در export. تست به spec موجود افزوده می‌شود تا CI آن را واقعاً اجرا کند.
- RPT-29A CI پس از باز شدن PR باید بررسی شود؛ نتیجه جدید در این سند هنوز تایید نشده است.

## RPT-29B — موارد باقی‌مانده و gate
- [ ] کامل کردن inventory EF configurations و schema/migrations/authorization و DateInputComponent موجود؛ verify تمام مسیرهای report با actual source.
- [ ] HTTP واقعی از backend روی SQL Server fixture همراه Angular browser؛ baseline login/role، inspect Table/View، join و related TOP، transformations/CASE/formula، filter lookup و manual، chart، export واقعی، rename، مجوز فیلد و org/soft delete. تست API ممنوعیت metadata و forged value؛ payload/SQL/result golden را ثبت کند. داده مصنوعی، credentials فقط test scope.
- [ ] Baseline UX: اندازه‌گیری زمان و تعداد تعامل با مرورگر واقعی، RTL/dark/light و screenshot، keyboard، clipping و loading/error؛ معیار quick report هدف <60s، انتخاب ستون یک اقدام، contextual actions؛ هیچ نتیجه اندازه‌گیری نشده را pass اعلام نکنید.
- [ ] Baseline performance: fixed fixture sizes، latency preview/lookup/export، warm/cold و environment؛ مقایسه بعد از هر مرحله.
- [ ] PDF 39 صفحه‌ای: ماتریس پذیرش نمونه‌های ساختاری، اطلاعات مبهم تایید نشده و schema واقعی لازم. فایل خصوصی وارد مخزن نمی‌شود.
- [ ] همه gateهای roadmap RPT-29 تکمیل شوند؛ سپس RPT-30. سبز بودن PR RPT-29A فقط اجازه merge همین زیرمرحله است، نه شروع RPT-30.

## روش اجرا
Backend: dotnet build web/web.csproj --configuration Release و dotnet test tests/Report.Engine.Tests/Report.Engine.Tests.csproj --configuration Release با REPORT_TEST_SQL روی SQL Server تست.
Frontend: npm ci و npm run build:mock، فرمان ChromeHeadless موجود در workflow. تست جدید با include موجود اجرا می‌شود.
هر PR کوچک، review exact HEAD و CI، تست منفی، UI evidence در تغییرات UI و به‌روز کردن changelog. RPT-29A هیچ تغییر قابل مشاهده در UI ندارد.
