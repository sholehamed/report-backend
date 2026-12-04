# RPT-24 — Fixed and runtime filter transformations

## Usage

- In شروط ثابت, choose a field and click تبدیل مقدار. For text yyyy/MM/dd use LEFT (length 4), optionally toInteger. Apply, choose the operator (e.g. >= or between for numeric output), enter the comparison value, then save.
- In فیلترهای زمان اجرا, select the source field, define transformations and configure the control based on the transformed type. For numeric year select a number/range control or a single/multiple choice.
- For lookup options choose دریافت از اطلاعات گزارش. When the display label uses the same source field, both lookup key and label use the transformed expression. A distinct label field retains its raw value. Search and paging remain in the existing lookup service; fixed predicates and system source scope still apply.
- Changing a transformation clears the fixed comparison values; incompatible operators are reset. For runtime filters manual options are cleared; an incompatible control is reset, including its options and lookup. This is deliberate to avoid comparing old values against a new expression. Canceling the dialog does not modify the document. Changing the base field clears the transformation. Legacy operators must be changed before adding a transformation.

## Compatibility and safety

Optional transformations on FilterRule and RuntimeFilter; absent/null/empty preserves the original binding. Null properties are omitted in JSON, including legacy revision serialization. Group nodes cannot have transformations. Existing filter controls and public endpoints are unchanged; runtime requests still send only filter GUID and values. Runtime field type is now the validated result type. Invalid transformations fail closed, including inactive runtime filters; inactive filters do not add SQL parameters. Hidden fixed fields fail closed and hidden optional runtime filters follow existing access rules. Lookup transformations are derived from the server-loaded authorized stored definition, not the user runtime payload. Both comparison and lookup use ReportExpressionSql. Mandatory organization and soft-delete predicates are unchanged.

Use both new versions together. Older editors should not edit a document containing transformations. No migration or additional dependencies. Date extraction from a text field does not validate the Jalali calendar; numeric conversion of invalid strings yields NULL. SQL functions can reduce index effectiveness. No change to formula or relation conditions yet (RPT-25). The backend SQL tests cover fixed and runtime predicates, transformed lookup keys/labels, authorization and mandatory scope on an isolated SQL Server fixture; not a full live report API/browser test.

## Regression
- Legacy serialization and no-transform SQL; inactive runtime filter does not change parameter list.
- Transformed numeric operators, options, invalid or unauthorized expressions, distinct parameter names.
- SQL Server lookup deduplication, fixed predicates, organization/deleted exclusion, selection matches transformed results, separate raw label.
- Frontend effective types and document API roundtrip; runtime value-only contract unchanged.
