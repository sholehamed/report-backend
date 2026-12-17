# RPT-39B — Saved Pivot, formula and Pivot chart blocks

Extend the version-1 ordered authoring draft with `pivot`, `rowExpressions`,
`datasetExpressions` and `pivotChart`. All data blocks use the verified dataset
occurrence. A Pivot chart also references one stable saved measure GUID and one
fixed mode (grouped/stacked). Stacked is permitted only for additive count/countRows/sum
measures; no client-supplied chart code, CSS or independent SQL. New optional
properties are omitted when null, keeping existing version-1 blocks unchanged.

Explicit visual saves must reference a currently saved Pivot/program/measure.
If an earlier editor deletes a definition, preserve the draft and permit the
legacy operation; the Advanced editor marks the missing reference and requires
repair/removal before the next visual save. Reset to Quick always works.
Preview uses existing role/org-authorized, revision-pinned Pivot and expression
endpoints, with the observed applied parameter inputs. No persisted sample data.
Duplicate blocks share a preview for the same dataset/scope, and a new observed
revision invalidates the cache.

Charts present bounded leaf categories from the already evaluated matrix; totals
and subtotals are not plotted as ordinary values. The chart may display only a
subset, explicitly labelled. Numeric plotting is approximate; exact source
values are retained for labels/tooltips. Stacking does not imply a new total
calculation. Existing print/export renderer remains unchanged until RPT-40.

Acceptance: persisted valid references, unconfigured/wrong dataset, missing
measure, inappropriate stacked ratio, legacy deletion preservation, reset,
revision-pinned client requests and result verification, sample bounds,
conditional expression styling, grouped/stacked chart mapping.
