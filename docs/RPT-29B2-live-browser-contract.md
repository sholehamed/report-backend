# RPT-29B.2 — Real Angular browser to HTTP/SQL baseline
Status: implementation in review. Do not mark the live browser gate passed until the separate live run succeeds.

## Baseline
RPT-29B.1 PR #27 merged both repositories. Backend 97/97 (run 49095113411), frontend 72/72 (run 49094406105). Base backend c6d651bb1e31b5955ea87d40d0de33c6beb7706f, frontend b3e38d4511341d7015068dda9337a94d9323b8f1.

## Scope
- Extend the existing real HTTP SQL fixture: dynamic lookup values and labels, organization/deletion exclusion, KPI for a single filtered result, XLSX contents, CSV/PDF consistency, denial of restricted lookup. Do not change runtime or schema.
- Expose the isolated fixture to a real Chrome Angular component test only when REPORT_BROWSER_READY_FILE and REPORT_BROWSER_DONE_FILE are explicitly configured. Bind random loopback port, CORS limited to localhost/127.0.0.1 Karma port 9876; fixture JSON contains URL and synthetic identifiers only. No test hooks in production. Timeout and cleanup on failure.
- Real Angular ReportViewer in ChromeHeadless, real HttpClient and real backend, test-only demo header interceptor. Read unfiltered rows, select manual zero from real dropdown, apply, verify row and semantic header, reset; call real chart, lookup and export services and validate payloads. Record observed interaction time in the live test log; not a human task usability measure.
- No new library or production UI changes. Separate live tsconfig; include the spec in ordinary mock TypeScript compilation scope without executing the live suite. Live test must fail if missing fixture metadata; no silent skip.

## Running together
Both repos private. The local runner is committed. A dedicated cross-repository GitHub Actions workflow is not part of this PR; repository access/configuration for a shared runner remains open. Ordinary independent PR CI cannot establish cross-repository runtime success; do not treat compilation or green mock CI as live evidence. Run matching branches together before merge, or matching main revisions after merge. No token or production credential is required by the local runner.
On Linux/WSL with .NET 9, Node 22, Chrome and an isolated SQL Server 2022 test instance (database creation rights), clone both, npm ci in frontend, set REPORT_TEST_SQL to test SQL connection only, then from frontend:
  bash scripts/run-rpt29-live.sh ../report-backend
The script runs the specific backend xUnit test, waits for atomic fixture metadata, generates a test-only TS file, runs Chrome, signals completion and waits for backend cleanup, restoring the generated file. Do not point REPORT_TEST_SQL to production. No persistent database data. Fixture test uses local demo role only, not company Identity.

## Gates
- Exact-head existing CI both repos plus separate live execution evidence; record pass/fail independently.
- Verify no hidden field names, other-org/deleted row, or incorrect manual value in results. Verify runtime filters unchanged across outputs.
- Remaining RPT-29: joins/related TOP and save/rename/advanced expressions in actual HTTP/browser, baseline full quick-design journey, human UX and screenshots RTL/dark/light/keyboard, performance fixture sizes, reference PDF acceptance mapping. Existing component and SQL compiler tests remain useful but do not replace these. RPT-30 gated until scope and remaining evidence reviewed.
