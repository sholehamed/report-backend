# RPT-35F.1b — Scoped saved definition (internal first increment)

RPT-35F.1a (#80) merged at eb713ab22fa1e1b5b5e64423a63c1b8b7426f810 after exact-head workflow 49241544108, job 151489029246: build succeeded, 293 passed, zero failed/skipped.

- Add a metadata-only saved definition read to the authoring service: same feature flags, author permission and role/org scope as capture. Read persisted relational identity, reopen the pinned sources with current authorization, recheck scope and cancel before return.
- Return only report GUID/name, catalog GUID, semantic manifest, server-resolved parameter target descriptors and stored parameter definitions. Do not return trusted routes, persisted identity, SQL, rows, runtime samples or cached output schemas. A configured default is part of the authored parameter definition, not a sample.
- No live SQL verification or execution grant: both flags are false. Source resolver authorization is not proof of exact SQL column permissions or lookup membership; those remain the responsibility of typed live preflight, options and preview. No write, migration, execution path change or flag activation.
- Tests: saved definition read without samples, stable binding targets, serialization boundary, wrong role/org, invalid id, disabled feature, source revocation and cancellation.
- Next: HTTP endpoints with no-store, bounded requests and safe errors; then Angular integration. This increment is internal only; require exact-head CI before merge.
