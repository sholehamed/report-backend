# RPT-23 — Output field transformations

## Usage

1. Open a report and add a text date field as an output.
2. In the output grid, choose **تعریف تبدیل** (define transformation).
3. Add LEFT, length 4. Optionally add integer conversion (TRY_CONVERT).
4. Apply the draft, change calculation to **گروه‌بندی**, and give the output a title such as سال تولد.
5. Add PersonelID as a separate output, choose distinct count, remove other unwanted plain outputs, and save columns. Preview the report; use the resulting year column as a chart dimension.

Each output has an independent GUID. A transformed raw column is not treated as a checked raw source field; selecting/deselecting all leaves transformed and other calculated columns intact. Duplicate copies the transformations, as well as the existing independent output behavior. Canceling the transformation dialog leaves the column unchanged.

## Compatibility

Optional `transformations` on OutputColumnDefinition; absent or empty means the old operand and SQL. Null is omitted from persisted JSON, preserving legacy serialization and revision behavior. Existing endpoints, database tables, source policies and permission model are unchanged. Existing report-field GUID remains the only dependency of these unary functions. The compiler resolves physical types from metadata for both save and execution; frontend type checks are advisory. SELECT and GROUP BY reuse the compiled expression and parameters; existing sorting, HAVING, result numeric metadata, paging, export and chart paths consume the same compiled output.

The transformation is applied before the chosen aggregation. RPT-23 intentionally disallows mixing transformations with CASE, advanced formulas or COUNT(*) on the same output; neither existing CASE nor formula semantics are changed. Clear the existing CASE/formula/aggregate conditions when needed, or duplicate the column. To change the source of a transformed output, remove transformations first. Transformations on fixed/runtime filters, formula conditions and relations are deferred to RPT-24/25.

Use backend and frontend RPT-23 together: an older frontend editor should not save a report containing transformations because it does not understand the new feature. No migration or package changes. Review real browser behavior after CI. Existing reports without transformations remain unchanged in SQL behavior. Text extraction does not validate Jalali dates. Numeric conversion returns NULL for invalid input, and such values may appear as a NULL group. Functions on a filtered field may be non-sargable.

## Verification

Backend: legacy roundtrip/SQL identity, transformed result type, authorization via existing field scope, invalid mode combinations, SQL Server grouping and paging. Frontend: function validation, Persian digits, transformed-column bulk selection preservation, API roundtrip. Existing suites continue to run.
