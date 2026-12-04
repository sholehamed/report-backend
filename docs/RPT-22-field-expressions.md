# RPT-22 — Field expression compiler (isolated foundation)

## Scope and compatibility

Adds `ReportExpressionSql`, `FieldExpression` and `FieldTransformation`. No existing execution call sites, API endpoints, report documents, EF models, permissions or frontend files are modified. The current report engine remains the default. No migration or package is required. This PR deliberately does not enable expressions in saved reports; integration is RPT-23/24.

## Contract

A field expression identifies a report field GUID and an optional ordered list of transformations. Each transformation has a whitelisted function identifier and exactly the specified string arguments. The compiler resolves a field against a **server-created authorized binding dictionary** (or applies transformations to a trusted server-created binding). Do not deserialize `FilterBinding.Sql` from client input. The output is a `FilterBinding` containing SQL and the resulting SQL Server type ID; parameter values go into the existing Dapper parameter list. Null or empty transformation lists return the original binding unchanged.

| Function ID | Input | Arguments | Result |
| --- | --- | --- | --- |
| left, right | text | length (1–4000) | text |
| substring | text | start (1-based), length (1–4000) | text |
| trim | text | none | text; removes ordinary spaces from both ends |
| upper, lower | text | none | text; uses source collation |
| length | text | none | bigint; SQL LEN excludes trailing spaces |
| replace | text | search, replacement | Unicode text; nonempty search |
| coalesce | text | value | Unicode text; null fallback |
| nullIf | text | value | Unicode text; matching value becomes NULL |
| toInteger | text or number | none | int; TRY_CONVERT |
| toDecimal | text or number | none | decimal(28,6); TRY_CONVERT |
| year, month, day | supported real SQL date | none | int; Gregorian calendar |

Supported input types are intentionally aligned with existing ReportFilterSql.Type. Legacy text/ntext, datetimeoffset, time and other unsupported types are not silently converted. Text numeric conversion treats blank ordinary spaces as NULL; malformed and overflowing numeric strings return NULL. SQL numeric conversions retain SQL Server rounding/truncation semantics. The text operations are not a Jalali calendar parser or validator. A Jalali string in yyyy/MM/dd format can use left or substring, with optional conversion to number.

Example JSON (not yet a report API contract):
```json
{
  "fieldGuid": "11111111-1111-1111-1111-111111111111",
  "transformations": [
    {"function":"trim","arguments":{}},
    {"function":"left","arguments":{"length":"4"}},
    {"function":"toInteger","arguments":{}}
  ]
}
```

All caller-controlled arguments are parameterized. Only fixed SQL fragments and fixed target data types are emitted. Unknown functions, extra/missing arguments, incompatible types and unauthorized fields are rejected. Limits: 8 steps, 256 characters per argument, 1800 existing+expression parameters when adding parameters. Compilation is atomic with respect to the parameter list.

## Integration requirements (next phases)

- RPT-23: append optional transformations to existing output definitions; preserve no-transform path and stored report compatibility; compile once per dimension and reuse identical SQL and parameter names in SELECT/GROUP BY; validate using result type before CASE/aggregation; preserve output GUID identity, ordering, field permissions, preview, export and charts. Avoid treating transformed columns as ordinary checked/raw fields or deduplicating them by source GUID.
- RPT-24: apply transformations to fixed rules and runtime filters; type-check controls/operators against the result binding; use identical transformations for runtime option lookup and runtime predicates, including paging/search and authorization. Keep legacy conditions and system source predicates unchanged.
- RPT-25: integrate with formula and relation conditions and related-record ordering where appropriate. Preserve ON/APPLY semantics and mandatory system filters. Add real end-to-end report tests. Additional functions (e.g. numeric math, date arithmetic and multi-field expressions) require explicit typing, validation and regression coverage.

Expression predicates may be non-sargable; no index or schema is changed. Do not promise performance equivalence to an indexed raw-column predicate.

## Tests

Unit tests cover empty transformations, type propagation, parameterization, injection-shaped values, malformed functions/arguments, access scope, parameter limits and atomic failure. SQL Server fixture verifies grouping/count-distinct and filtering by extracted Jalali year, month extraction, NULL/blank/invalid values, Unicode functions, numeric conversion and date parts. The existing CI job runs the entire Report.Engine.Tests project with SQL Server and Release build. These tests exercise the compiler with existing helpers, not a fully integrated report API (intentionally deferred).
