# Local designer playground (post RPT-42)

The frontend start:designer launcher reuses the actual restricted-login SQL
integration fixture, not fake report JSON. It creates a unique disposable
Rpt31Meta_* database and reader login on the explicitly supplied **local test
SQL Server instance**, authors sample query/composition/independent reports
and serves the real designer endpoints on loopback. The manual-only
REPORT_BINDING_BROWSER_MANUAL flag requires the extended layout/Pivot handshake,
a loopback SQL Server name and no CI/load mode; permits a bounded 60-minute
interactive session; enables generic expression and visual layout features
during that session only. The existing CI handshake remains eight minutes.

No production endpoints, Identity, flags, data, or schema upgraded. The local
host role and optional signed export owner are synthetic fixture identities,
never company Identity. Native PDF/output jobs require the reviewed tools
bundle and merger paths; optional. Graceful launcher stop signals the fixture
to clean up its uniquely named database and login. An interrupted or forcibly
killed fixture may require manual cleanup on the test instance. Do not use
production credentials or production SQL Server. See the frontend document for
the command and prerequisites.
