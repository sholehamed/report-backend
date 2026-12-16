# RPT-38e — revision-bound expression persistence

Backend #181 passed 533/533 engine regression, native PDF and paired print HTTP/SQL fixture; merged ba635b47a9bdcd288bef21e372fc3b8d537ec0cf.

Persist optional Expressions on the existing version-1 layout JSON, not in new tables. Old documents omit the section; empty programs canonicalize to null. One program per authorized dataset occurrence and row/dataset scope, maximum 16 programs and 256 total computed cell IDs, existing per-program AST and symbol bounds. Duplicate scopes/cell IDs, invalid binding shape and cross-program references fail closed. Every open and save recompiles programs against the freshly verified saved report. No raw runtime values, aggregate snapshots or compiled executable code are persisted.

Internal SaveExpressions is a separate operation using the existing source stamp, expected revision, size/budget, scope checks and EF optimistic concurrency. Only explicit expression save may change or clear programs; empty list clears, null is invalid. Table-only save rejects attempted expression injection/overwrite and preserves existing expressions. Print and pivot saves preserve expressions and expression save preserves tables, print settings and pivots. Section preservation is independent of the expression flag; saving or executing expressions requires the default-off flag.

Internal PreviewSavedExpressions accepts report ID, exact layout revision, dataset and scope plus typed logical inputs only. The persisted program is the sole source of formula definitions. Reuse authorized expression preview and recheck saved layout/source/role/org/revision before returning. Complete aggregates still require complete-read gate. No public endpoint, Angular editor, conditional formatting or integration into ordinary preview/export yet; old renderers remain unchanged. No SQL migration.

One new isolated contract test and extended real SQL fixture cover legacy null, duplicate scopes and cells, cross-scope references, immutable canonical program, stale revision, disabled save/run, unauthorized dataset, 104-row aggregate and filtered empty result, Persian row expression, preservation through table/print/pivot edits while feature disabled, explicit clear and other section preservation. CI pending.

Next: expose bounded authoring and saved preview contracts behind the existing authorization path; then conditional formatting and frontend formula builder, followed by shared rendering/export integration.
