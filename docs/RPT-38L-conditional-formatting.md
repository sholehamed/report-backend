# RPT-38L — conditional formatting of expression results

An optional conditionalFormat on a calculated definition references a boolean result cell
in the same dataset/scope and selects a fixed semantic tone (positive, warning,
negative, emphasis). It may target its cell or the entire calculated result row.
One whole-row rule per program avoids ambiguous precedence; true applies, false
and null do not. Cell formatting overrides row formatting. No CSS, HTML, new
field access, external resources, client-side expression evaluation or schema
migration. Old programs without formatting retain their exact serialization.
The existing expression validation, revision-CAS storage and authorized layout
preview carry the optional presentation metadata.

The paired Angular editor and renderer are next; their CI must pin this revision.
Test same-program boolean references, invalid tone/target, duplicate whole-row
rules, true/false/null values and real SQL save/preview. Formatting of ordinary
tables, general visual-layout widgets and export rendering are outside this
increment. Feature defaults are unchanged. CI pending.
