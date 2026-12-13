# RPT-29B.1 — HTTP/SQL و browser component baseline
Status: implementation in review; full RPT-29B remains open.
Base: backend 8dab116c28ba20bbaf94a8a595744c3c87de33f6 (96/96); frontend 7339351e55ca1ac58f1687d9e9f8e285f1e7d408 (71/71), RPT-29A PR #26 merged both. Verified CI logs 49093816441 and 49093221818.

## Scope / acceptance
- Backend: isolated Kestrel HTTP host with real Report/Table endpoint mappings, MediatR application services, EF SQL Server and Dapper. Unique disposable test database from REPORT_TEST_SQL, never production appsettings; seed only synthetic rows, table and view and restricted role grants. Check inspect Table/View, role-scoped semantic catalog and preview, manual zero filter, deleted/other-org exclusion, denied role, and CSV/PDF data via actual HTTP. No production code, package or migration changes.
- Test host config explicitly enables local demo role and organization, not production identity. Test exception middleware is fixture-only. Test is not validation of the real Program startup or corporate SSO.
- Frontend: actual RuntimeFilterPanel in Chrome with mock HTTP definitions, manual options/zero, apply/reset via rendered buttons, loading/error behavior. Existing shared dropdown overlay and geometry tests remain. This is browser component testing, not Angular running against real backend.
- CI must execute the tests, not just compile. Test fixture only runs with REPORT_TEST_SQL; missing configuration fails on CI. Do not merge until exact-head CI is green.

## Findings from source inventory
- ApplicationDbContext applies assembly configurations and Restrict deletes. TableConfiguration has soft-delete query filter and physical name fields; ReportConfiguration stores JSON concurrency tokens; ReportFieldConfiguration maps legacy output fields. PermissionConfiguration has filtered unique active role/field/org index. Existing schema scripts are not proven applied on customer DB.
- ExternalService.GetCurrentRoleGuid has explicit TODO for company resolver and fails closed outside local opt-in demo. Organization resolves authenticated claim or local explicit demo GUID. Program and infrastructure startup depend on environment/local DB settings; hardcoded SQL connection configuration requires remediation before portable deployment, without copying credentials into docs.
- Table InspectSource handler exposes physical metadata and does not itself enforce role; endpoint group authorization is commented out. Treat physical inspect as an admin boundary; verify actual deployment gateway and implement authorization before publishing Custom SQL. Do not silently change legacy admin behavior in a test-only PR.
- Legacy runtime date UI uses native date fields; keep ISO wire contract and add Jalali presentation in RPT-33. Existing manual/lookup functionality is reused.
- PDF export currently means PDF data endpoint plus browser renderer, not server-side PDF file.

## Remaining gates (RPT-29B.2+)
- Real Angular-to-HTTP E2E with browser against isolated seeded backend, chart, joins, related TOP, expressions, lookup, save/edit/rename and negative authorization cases. Verify actual startup and corporate Identity separately.
- Measure user journey time/click count, RTL, dark/light and keyboard, actual screenshot and performance on fixed fixture. No measured UX result yet.
- Complete structural acceptance matrix against scanned PDF; validate unreadable requirements with owner. No real data or PDF in Git.
- RPT-30 remains gated until remaining baseline work reviewed; if security gap needs changes, separate explicitly scoped PR.

## Test commands
Existing CI commands unchanged. New backend spec auto-included by SDK; frontend test appended to existing included report-filter.spec.ts. Record exact-head CI results after execution.
