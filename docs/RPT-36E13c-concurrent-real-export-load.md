# RPT-36E.13c — concurrent real-format export acceptance

Backend #162 passed all three workflows at head 7916341ce8b0e6f28b05c503023b35aeaf983331 (baseline 49702389911, native PDF 49702389886, paired HTTP 49702389830). Full baseline 483/483, no skips. Merged bb1af50a5a80c8ca037990c01cfc78f29b46788a.

## Observed single-job metrics

| Format | Rows | Ready seconds | Download seconds | Observed CPU seconds | Baseline RSS bytes | Peak sampled RSS bytes |
|---|---:|---:|---:|---:|---:|---:|
| CSV | 22208 | 13.487 | 2.331 | 7.58 | 1358684160 | 1361575936 |
| XLSX | 22208 | 10.277 | 2.335 | 7.24 | 1361575936 | 1367785472 |
| PDF | 2208 | 12.896 | 2.414 | 10.57 | 1367785472 | 1817329664 |

The PDF had 122 pages. All three native exports and access boundaries passed content validation. The process-tree RSS sums can double-count shared pages, and the CPU sampler can miss short-lived processes. SQL Server and the Python client are excluded. The unequal row counts prohibit a direct throughput comparison.

## New concurrent scenario

- Paired fixture only, opt in with REPORT_BINDING_BROWSER_EXPORT_CONCURRENT=true; requires the existing large authenticated export fixture. Two independently composed hosted worker loops share the same durable SQL queue, private storage and native renderer singleton. Test caps: two running globally and per organization, two simultaneous PDF render slots. No production defaults or runtime registration changes.
- Admit two distinct PDF requests, a CSV and an XLSX before enabling the workers. Confirm all four are durably queued with zero attempts. The second PDF has a different right-side parameter: its second dataset also contains the score in the right column, so the two PDFs must contain respectively 2208 and 3312 score cells.
- A strictly authenticated, loopback-only fixture snapshot reads minimal owner-scoped durable metadata. Assert a single SQL snapshot contains two simultaneously running PDF jobs, never observe more than two running jobs, and all four eventually succeed on attempt one. This observes overlapping durable jobs, not exact simultaneous execution of Chromium instructions.
- Download every artifact through the actual authorized HTTP path, verify all values and counts, MIME and no-store, reject cross-owner access. Validate both PDFs with native Poppler and verify full 22208 rows each in CSV/XLSX. Capture batch drain time and sampled process-tree CPU/RSS; retain single-job checks after the concurrent batch (warm renderer).
- Not a multi-server or production capacity benchmark: two workers share one test process, data has low cardinality, and the PDF row count is smaller than spreadsheet workloads. No arbitrary machine-specific SLA threshold. Further work: offline deployment acceptance and company Identity integration.
