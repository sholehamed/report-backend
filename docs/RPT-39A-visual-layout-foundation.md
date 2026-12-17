# RPT-39A — Versioned visual layout authoring

Start the optional Advanced designer as a bounded, ordered flow of presentation
blocks, distinct from SQL/query definitions and existing table, pivot, expression
and print settings. Quick reports need no visual draft. Returning to Quick
explicitly clears only the visual draft, not report sources, parameters, table
designs, pivot definitions, expressions or print settings.

Version 1 supports plain text (with a fixed title/body and logical alignment),
dataset tables (the existing authorized dataset occurrence, with the current
saved table design when present), dividers, spacers, signature placeholders and
page breaks. Block GUIDs are stable; order is flow order, so growing tables cannot
overlap following content. No arbitrary HTML/CSS, URLs, external assets, raw SQL,
stored row values or arbitrary positioning. Bounds: at most 64 blocks, text at
most 2,000 UTF-16 characters per block, total text at most 24,000, and spacers 4–120
mm. Every table reference must belong to the freshly reverified report. A
nonempty draft is optional; explicit null resets to Quick.

The separate Layout/Visual/Save CAS endpoint requires an explicit revision and
visualLayout (null for reset), reusing the author role/org and source-stamp guard,
strict JSON boundary and existing layout row. The feature gate
Report:EnableIndependentVisualLayout defaults false. Legacy table, print,
pivot and formula saves preserve the draft; the table-only endpoint cannot
mutate it. Existing layout documents without it retain their wire shape. No DB
migration. The draft is authoring-only at this step: existing execution/exports
continue to use the established renderer until RPT-39/40 runtime integration.

Acceptance: canonical order, semantic labels, detached data, exact kind-specific
shape, report membership, invalid references, size/control bounds, explicit
null versus omitted value, revision conflict, disabled flag, role/org denial and
legacy preservation/reset. Add a typed matching Angular designer after the
backend contract is green; later blocks for pivots, formulas, charts and secure
assets can extend the versioned allowlist.
