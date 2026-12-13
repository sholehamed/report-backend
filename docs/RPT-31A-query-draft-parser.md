# RPT-31A — Custom SQL draft contract and structural parsing
Status: implementation in review. RPT-30 complete: backend 97/97 (run 49099433681), frontend 77/77 (run 49100014322), PR #30 backend and #31 frontend merged.

## Design decision and acceptance
- Use Microsoft.SqlServer.TransactSql.ScriptDom 161.8919.0, pinned SQL Server 2022 grammar (TSql160Parser), confirmed package exists on NuGet. One new backend package. No regex-based SQL parsing. Parser runs offline; no SQL connection, metadata inference, query execution, endpoint, storage or UI route in this substep.
- Draft contract: semantic title, registered catalog GUID, SQL text, typed parameter definitions with semantic label, name, required/optional and source (user/system). Version 1. Supported MVP scalar types text, integer, decimal, boolean, date, datetime, identifier. Values, lengths/precision, defaults, binding and system context will be defined before execution. No arbitrary SQL type names. Parameter names are ASCII identifiers prefixed with @; case-insensitive uniqueness and exact declared/used agreement. No client values for system parameters in later execution.
- Structural analysis: bounded SQL text, one batch and one SELECT statement, no INTO, variable assignment, cross-database/server references, temporary tables, global variables or external rowset sources. Visit nested expressions; collect named object references and variable references from AST, not comments or strings. These are syntactic references (including CTE aliases), NOT resolved dependencies or field lineage. Structured diagnostics contain codes and positions, not raw parser messages or SQL fragments.
- Every analysis result has executionAllowed=false, including valid drafts. Unrecognized syntax, functions, table sources, hints and SQL scope/lineage must undergo explicit fail-closed authorization before future execution. Structural screen alone is not a security sandbox; no execution path added. No endpoint for SQL authors until real author permission is available.
- Frontend draft model mirrors version 1 and validates simple title/parameter shape locally; server parser remains authoritative. No editor or registration UI yet.
- Tests: SELECT, nested CTE/union, parameter references and strings/comments, unknown/duplicate/unused parameters, malformed or multi-statement SQL, DML/DDL/EXEC/INTO, external sources, cross-db, global/temporary names, and invariant that execution is never allowed. Existing suites retained.
- Next: persist non-executable drafts with revision, author authorization, secure connection, catalog resolution and complete AST/lineage policy; then typed binding and metadata inspection. No arbitrary SQL execution until these gates, corporate Identity, and outstanding live acceptance are resolved.

## References
https://www.nuget.org/packages/Microsoft.SqlServer.TransactSql.ScriptDom/161.8919.0
https://learn.microsoft.com/en-us/dotnet/api/microsoft.sqlserver.transactsql.scriptdom.tsql160parser?view=sql-transactsql-161

## Remaining baseline
Live Angular-to-API execution, human UX measurement, scanned PDF acceptance mapping and production Identity remain open. No schema migration in this substep.
