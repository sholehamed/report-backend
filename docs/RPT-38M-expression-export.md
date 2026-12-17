# RPT-38M — Saved expressions in export and print

Computed expressions accompany their source dataset as separate calculated
sections (row formulas or dataset summaries). CSV provides the values in
separate files, XLSX in worksheets, and PDF in printable sections. The
existing download endpoints and feature flags remain unchanged. CSV is a
plain-text format; fixed semantic colors are applied only in PDF and Excel.
The saved conditional-format predicate is evaluated server-side.

Streaming exports evaluate the whole verified raw spool, not just the first
100 rows. Aggregate state is limited to the approved bindings and uses the
same exact rational calculation as buffered evaluation. A second spool pass
is used for row expressions dependent on aggregate values; no second SQL
query is made. Computed sections share the existing private disk/byte budget
and the entire output is discarded on any capture/authorization failure.
Buffered output retains existing row/cell/byte limits; print previews retain
the visible sample and explicitly label calculation coverage. Disabling the
expression feature prevents full exports of layouts with saved expressions
rather than silently dropping their values.

Computed sections are presentation-only. Their synthetic identity is not a
query source, catalog entry, data binding, or public request parameter.
Inserting calculated cells into arbitrary positions of ordinary tables is
outside this export step.

Tests cover more than 10,000 streamed rows, mismatched replay counts, empty
aggregates, semantic styles, native output rendering and real authorized SQL
with 104 rows, including the rows beyond the 100-row preview.
