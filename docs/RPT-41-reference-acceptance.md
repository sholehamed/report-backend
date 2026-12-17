# RPT-41 — Reference report structural acceptance

Source: the supplied 39-page scanned reference PDF. All pages inspected visually
in page order; this is a structural inventory, not OCR, not a reconstruction of
the source data, and not approval of any laboratory calculation. Page numbers
are PDF positions, not printed page numbers. No source images, real records or
signatures are stored in the repository.

## Mapping

A = project/statistical summary; B = grouped/wide detail; C = runtime selection;
D = laboratory forms. Use authorized datasets/query revisions, persisted table
designs, generic formulas and ordered visual blocks; do not introduce a separate
report engine or encode a laboratory-specific rule without validation.

| Page | Group | Visible structural pattern | Mapping / remaining fidelity |
|---:|:---:|---|---|
| 1 | A | Dense administrative checklist/matrix, section labels and sign-off | Multiple tables, grouped headings and signature; exact fixed form/body spans pending |
| 2 | A | Project counts by categories, total and percentage rows | Grouped headers, two footer rows, weighted percentage |
| 3 | A | Project matrix, grouped measures, inactive/shaded cells | Grouped headers and footer; applicability rules and per-cell shading pending |
| 4 | A | Landscape category counts and percentage rows | Landscape print, grouped table, footer |
| 5 | A | Landscape project/compaction matrix, shaded areas | Grouped headers and footer; applicability rules pending |
| 6 | A | Simple project/sample counts, failed count, sum and percent | Representative A: complete-dataset footer with weighted ratio |
| 7 | A | Very wide landscape project summary | Wide grouped header, totals/percent, landscape; confirm legibility |
| 8 | B | Name-based detail with grouped test-result columns | Representative B: grouped header and labeled fields |
| 9 | B | Similar name-based grouped result table | Reuse B pattern with different authorized fields |
| 10 | B | Name/row labels spanning repeated measurements | Grouped headings; merged body cells not promised |
| 11 | B | Wide asphalt-related measurements with nested heading | Nested headers, numeric fields, landscape |
| 12 | B | Multiple physical/material measurements, wide grouped heading | Nested headers, numeric fields |
| 13 | B | Name and soil-compaction measurements | Grouped table |
| 14 | B | Name and asphalt-compaction measurements | Grouped table |
| 15 | B | Compact named test-result list with title | Text and flat/grouped table |
| 16 | B | Very wide multi-section worksheet | Nested header and landscape; body cell spans and print fit require review |
| 17 | B | Wide summary strip of test results | Grouped headers and landscape; fit check |
| 18 | C | Parameter form, selection fields and range-like controls | Semantic runtime parameters; exact field types unclear |
| 19 | C | Similar parameter form with different report selection | Reusable parameter definitions; exact fields unclear |
| 20 | C | Selection form with additional faint choices | Reusable parameter definitions; unreadable choices not inferred |
| 21 | C | Form with multiple selectable options | Representative C: scoped shared/dependent options and input validation; confirm choice semantics |
| 22 | C | Similar form and different option list | Independent runtime parameters; confirm choice mapping |
| 23 | C | Similar form and differing choices | Same C pattern |
| 24 | C | Degraded scan of selection form | Same C pattern; exact options unknown |
| 25 | C | Extensive selection/checkbox list | Parameters and options; confirm single/multi-select rules |
| 26 | C | Degraded selection form and checkbox list | Confirm choice labels and allowed values |
| 27 | C | Degraded form and additional selector rows | Confirm selection dependencies |
| 28 | C | Selection fields, options, range-like controls | Same C pattern; confirm required/default/range rules |
| 29 | C | Similar selection form with different options | Same C pattern |
| 30 | C | Legacy application screenshot with tree/grids | Context only; no separate report template or copied UI |
| 31 | D | Landscape worksheet with measurement groups and repeated rows | Grouped headers, dataset and generic calculations; exact body merges pending |
| 32 | D | Wide soil measurement table with repeated bands | Grouped headers and dataset rows; exact bands pending |
| 33 | D | Dense nested laboratory headings (including CBR) | Nested headers, numeric columns/formulas; exact domain calculations pending |
| 34 | D | Sand equivalent, material fracture and two limits tables | Representative D: separate datasets, title, ordered table blocks; precise side-by-side placement/body spans deferred |
| 35 | D | Two separate material/asphalt measurement tables | Ordered text/table blocks with independent summaries |
| 36 | D | Asphalt compaction table with multi-line headings | Grouped header, numeric data, formulas |
| 37 | D | Graded material measurements, grouped headings and total/results | Grouped header, weighted/arithmetic footer; confirm domain formula |
| 38 | D | Two independent specific-gravity forms, labels as rows | Multiple datasets; transpose/fixed-grid geometry requires template design |
| 39 | D | Sieve/gradation headings with three repeated sections | Multiple ordered tables and labels; confirm cumulative calculations and fixed geometry |

## Representative synthetic acceptance

| Pattern | Regression evidence (existing and extended in this PR) |
|---|---|
| A / p6 | `ReportTableFooterContractTests.ReferenceProjectSummaryUsesWeightedTotalsAndBlankZeroDenominator`: 100 samples, 10 failures, 10% weighted; two footer rows, null zero denominator, reject incomplete scope. Also `ComputesWeightedPercentageAndNullAwareAggregates` and `AggregatesOneHundredThousandPrivateSpoolRowsWithoutLegacyRowCap`. |
| B / p8 | `ReportTableLayoutContractTests.NestedGroupsDeriveHorizontalAndVerticalMergesWithoutOverlaps`, `Accepts64ColumnsAndRejects65`; `IndependentReportExcelTests.PreservesMergedHeadersWidthsAlignmentPrintTitlesAndVisibleFooter`. Paired actual Angular/API/SQL fixture authors two merged headers and asserts rendered cells, row samples, grouped totals and real PDF. |
| C / p21 | Paired actual Angular/API/SQL fixture “captures two pinned query occurrences, authors shared dependent values, saves and reopens actual SQL previews”: shared three-level parameter cascade, clearing stale children, alternate valid selection, actual route and data checks; mixed query/composition journey also verifies empty results and wrong-role denial. |
| D / p34–35 | Extended `IndependentVisualTabularExportTests.VisualExportsFollowSavedFlowUseCompleteRowsAndExactPivotWithoutExposingOmittedData` and `IndependentReportPdfDocumentTests.VisualStreamingPdfPrintsCompleteDataInSavedOrderWithExactPivotAndFormulaReferences`: independent second dataset after a page marker, distinct schema and values, precise CSV and Excel order, PDF chunk/HTML order, no omitted dataset leakage. Paired actual browser fixture reverses two saved table datasets in visual flow and checks their separate headers, scopes, signatures and Quick restoration. RPT-40C retains live real hosted exports and native PDF assembly coverage. |

## Gate and constraints

- These are representative synthetic structural tests, not 39 deployed business
  templates. Existing regression evidence was already present at RPT-40; new
  assertions require both PRs' exact-head CI before acceptance.
- Actual table/field mappings, parameter option domains, applicability rules,
  laboratory formulas/units/rounding and trusted examples must come from the
  process owner and authorized data source. Do not copy the scan's divide-by-zero
  placeholders; null/empty handling is intentional in the generic engine.
- Ordered vertical flow, safe text/signature placeholder, nested table headers,
  totals and page breaks are available. Exact fixed forms, side-by-side layout,
  body merge/rowspan, dynamic cell applicability shading, repeated page
  decorations and arbitrary graphical assets remain outside this acceptance.
  Wide print fit and Persian font appearance require manual target-environment review.
- Excel/CSV are tabular projections; neither is a pixel-perfect PDF or an
  executable laboratory worksheet. Preview sample is not a full export.
- No production flags, schemas, API contracts, migrations or existing business
  data are changed. Rollback is reverting test/docs changes. Keep new features
  opt-in until RPT-42 quality and rollout review. Actual template approval and
  any required deferred visual fidelity remain explicit release decisions.
