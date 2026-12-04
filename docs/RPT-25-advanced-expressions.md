# RPT-25 — Advanced field expressions

## Features

- Report-scoped advanced relation editor: optional transforms on the left condition operand and (for column comparisons) the opposite operand; optional transforms on destination sort fields before TOP. Only semantic report-field IDs are accepted.
- Registered source relations: same unary transformation chains on either condition operand, with existing explicit apply-to-existing-reports behavior; primary equality key is unchanged.
- CASE: define transformations first on an output column, then define CASE. The existing CASE rules compare against the transformed type and return Unicode text. Clear CASE before modifying its input transformation. COUNT(*) still cannot be transformed.
- Advanced formula: optional independent transformation chains on primary and second operands and on each condition field. Number-dependent formulas require numeric results. Opening formula editor on a transformed column copies its transformation into the formula draft; applying moves it into the formula definition. Cancel preserves the original column.

## Usage example

In a report, select the related-record settings on a link. Set a condition on an appointment text date using LEFT length 4, then toInteger, and compare with a year value. Alternatively compare with a numeric field on the opposite source; transform that operand independently when necessary. Set TOP 1 and a destination sort expression. Conditions are evaluated before TOP. For CASE, add LEFT 4 to a date column, then define the desired category branches and group by the result.

## Compatibility and security

Optional JSON properties are omitted when null; absent/empty chains preserve previous SQL. No schema or package changes. Both frontend/backend releases should be deployed together; older clients should not edit reports with transformations. All functions use ReportExpressionSql, fixed SQL fragments, server-bound field identifiers and Dapper parameters. No new field references are embedded in transformations. Existing dependency checks remain on base and opposite fields. Registered relation reversal changes the side markers, not the associated transformation chain. Existing mandatory source policies and primary join equality are kept; primary key tie-breakers remain raw even when a transformed key is sorted. Related source limits and scope are unchanged.

CASE is now compatible with output transformations; transformation changes are deliberately blocked while CASE is set, to avoid invalidating comparisons. Formula conditions and operands have independent transforms; top-level output transformations on formula definitions and COUNT(*) remain disallowed. Changed source, relation side or kind clears the corresponding stale transformation; changing condition transformation resets comparison values. Formula editor changes are applied only on confirmation. Transformation editor is shared with filters and uses a higher overlay z-index for nested dialogs. Manual focus, clipping, RTL and dark/light verification remain necessary.

## Tests

SQL Server fixtures cover transformed JOIN reversal and type checking, OUTER APPLY with eligibility and transformed sort before TOP, preserving missing related rows and mandatory deletion exclusion, transformed conditional sums, binary operands and zero divisor, CASE grouping. Existing regression tests run unchanged except the previous explicit rejection of transformed CASE, now replaced by positive coverage. Frontend tests cover payload, typed operand validation, field scope, and stale transform clearing. These are isolated compiler/fixture and client tests, not a full live browser or production DB validation.

## Deferred

Additional function catalog entries (ROUND/ABS/date arithmetic etc.), true Jalali parsing, arbitrary user-defined SQL, and performance optimization for expression predicates are not included. The current whitelisted 15 functions are available in the new contexts.
