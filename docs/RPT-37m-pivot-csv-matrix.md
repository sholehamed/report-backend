# RPT-37m — CSV matrix rendering for saved Pivot

Frontend #89 passed 205/205 mock, 21/21 real browser and 1/1 isolated SQL fixture; merged bcd76c12f813ce94a17d355d9a94f6f626faca11.

This increment implements the internal CSV renderer for the already authorized, revision-pinned server-owned saved pivot result. No client-supplied matrix, new HTTP endpoint, feature activation, schema migration or change to existing dataset export. Two header rows preserve dynamic column groups and measures; row scope and JSON tuple keys distinguish leaves, subtotals, null, empty string and literal values. The last row contains the exact server-computed column/grand totals, including ratios, never sums of visible cells. UTF-8 BOM, CSV escaping and existing spreadsheet formula neutralization protect labels; numeric text is preserved in the file (spreadsheet auto-import precision is not guaranteed). CSV does not preserve visual merges or formatting.

Reject invalid shape, duplicate keys, malformed numeric values, excessive matrix dimensions and more than 24 MB output rather than truncate. Respect cancellation. Existing complete-data Pivot limit remains 10,000 rows and 65,536 aggregate values. Unit cases and the existing paired SQL/HTTP fixture cover exact saved and empty-filter results. CI pending.

Next: XLSX/PDF rendering and a separately guarded authenticated download path with revision and permission rechecks; then actual browser acceptance. Dynamic grouped chart series from Pivot are deferred to the chart/layout integration milestone; existing grouped chart behavior is unchanged.
