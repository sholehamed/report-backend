# RPT-36E.13b — real-format report load acceptance

Backend #161 passed all three workflows at head 9dcb94fd5aa3d79cb1e53e8b040c5b79f8670085 (baseline 49700582037, live PDF 49700582073, paired HTTP 49700581924). Full baseline 483/483, no skips. Merged f65e1792b93a92ac3384842af21381bb56041379.

## Observed RPT-36E.13a metrics

24 admission attempts, 12 unique jobs, four hosted workers sharing real SQL and private storage, peak three running, 201326592 bytes (192 MiB) successfully verified. Admission waves took 14675 ms; queue drain including heartbeat gate 12971 ms. Sampled managed heap before 45234568 bytes and maximum 72195952 bytes (approximately 43.14 and 68.85 MiB); diagnostic only, not process RSS or isolated renderer memory. No duplicated renders or partial stage files in this run.

## New test profile

- Preserve all existing 104-row content assertions and the smaller Angular browser fixture. At the end of the paired backend fixture only, opt in via REPORT_BINDING_BROWSER_EXPORT_LOAD=true. Seed 10000 new 1.23 rows and 1000 new 12.34 rows into disposable SQL, plus forbidden organization/deleted sentinel rows. Use actual restricted-login query and composition, pinned layout, strict JWT, hosted worker and private authorized downloads. No production config changes.
- CSV and XLSX each must contain 11104 rows per dataset (22208 total), with exact value-frequency comparison of every row in both datasets; reject extra, missing or unauthorized rows. Validate CSV index full vs preview count, ZIP integrity, native worksheet parts and MIME.
- PDF filters the shared minimum to 12.34, with 1104 rows per dataset (2208 total). Set 200 rows per PDF chunk for this test profile. Require native merged PDF, at least 12 pages and exactly 2208 extracted score values, without low-score or unauthorized sentinel values. This deliberately smaller PDF workload accounts for native page-rendering cost; it is not an equal-row performance comparison against CSV/XLSX.
- Process one format at a time; measure admission-to-ready and authenticated download elapsed time. Sample Linux fixture process tree (testhost and discoverable Chromium/Poppler descendants) every 250 ms. Report baseline/peak summed RSS, observed CPU seconds and sample count. Summed RSS can double-count shared pages, CPU can miss short-lived processes, SQL Server and the Python client are excluded. Results are fixture-specific diagnostics, not isolated renderer peak memory, cross-machine throughput or a production SLA. No machine-dependent speed/RAM threshold.
- Validate cross-owner denial and private no-store downloads. Existing baseline and native text PDF workflows stay intact; the paired HTTP workflow uses the larger profile. Do not merge until all three workflows are green. Next: repeat under larger/concurrent real renderer profiles where practical, and offline installation/production Identity acceptance.
