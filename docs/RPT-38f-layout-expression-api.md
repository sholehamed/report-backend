# RPT-38f — expression authoring API

Backend #182 passed 534/534 engine regression, native PDF, font sanitizer and paired HTTP/SQL fixture; merged 8c2cbf9c929790a1bedbe4d03ff9cac4261ee55a.

Five POST routes under Designer/IndependentReports/Expressions:
- Catalog: report ID, dataset occurrence, row/dataset scope and logical parameter inputs; returns verified field shape/label/type, allowed aggregates, eligible parameter IDs/labels/types, function signatures and compiler limits. T represents one consistent concrete type within a function signature. Dataset scope exposes fields for aggregates only, not direct row references.
- Validate: report ID, proposed program and logical inputs; compiles against verified metadata, returns canonical program, derived symbols and complete-read requirement without executing result rows.
- Preview: same draft inputs; existing scoped authorized execution, capped computed values, no raw row/SQL parameter map.
- Save: required nullable expected revision (null means create), complete expression list and logical inputs; uses the existing revision-CAS store, empty list explicitly clears.
- SavedPreview: required exact revision, dataset and scope, logical inputs only; no client-supplied program for saved execution.

All routes reuse the existing independent report HTTP boundary, typed response description, strict unmapped JSON rejection, 1 MB request bound, 25 second timeout, no-store and safe error envelope. Sensitive requests use the established marker. Both layout and expression flags are required; complete aggregates additionally require the complete-read flag. Catalog and validation reopen the report and use existing role/org/source/parameter preflight; catalog excludes physical table and column names and system/hidden/unsupported parameters. Save and saved execution use existing revision and scope checks. No new permission grants, physical schema access or arbitrary SQL.

Extend existing route name, API description, NSwag and malformed HTTP request tests, plus live SQL handler fixture for catalog, validation, draft, CAS save and saved preview. New positive HTTP browser end-to-end acceptance and Angular UI remain separate; this increment tests actual SQL handlers and invalid HTTP envelopes. No renderer or migration changes. CI pending.

Next: Angular typed API integration and formula editor, conditional formatting and shared preview/export rendering.
