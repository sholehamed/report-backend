# RPT-35F.2 — Independent report HTTP authoring contract
RPT-35F.1b (#81) merged at 3d74e2797cf0c5abde5ca8b4d1958dbd47b68db1 after workflow 49243755450 / job 151496378810: 293 passed, zero failed/skipped.

All routes are POST under the existing Report group, prefix Designer/IndependentReports. JSON uses camelCase. All requests are sensitive MediatR requests; server owns scope, trusted identity, routes and target descriptors. Feature flags remain default-off.

| Suffix | Body fields |
|---|---|
| Draft/Capture | manifest |
| Draft/Read | draftGuid |
| Draft/Discard | draftGuid |
| Draft/Validate | draftGuid, document, sampleInputs (optional) |
| Draft/Options | draftGuid, document, parameterId, inputs (optional), page (default 1), search (optional) |
| Create | draftGuid, name, document, sampleInputs (optional) |
| List | page (default 1) |
| Definition | reportGuid |
| Options | reportGuid, parameterId, inputs (optional), page (default 1), search (optional) |
| Preview | reportGuid, inputs (optional) |

- Request body is read with a strict 1,000,000-byte cap (including unknown-length bodies), JSON only, max JSON depth 64, unknown properties rejected. No raw binding exception response. Request cancellation propagates; a 25-second linked budget covers body read and handler work. Existing service-level execution budgets remain unchanged.
- All responses from handlers, including errors, use Cache-Control: no-store. Invalid/denied requests return a generic Persian 400; oversized 413; unsupported content type 415; unexpected exception generic 500. No raw SQL, exception messages or request echo. Existing report endpoints and middleware unchanged. Manual body parsing does not infer a typed OpenAPI request body; the table above is the request contract until explicit OpenAPI metadata is added.
- Draft metadata and saved definition are not live schema verification or execution permission. Create returns only saved ID/name and verified schemas; Preview is existing author-only bounded preview, not production execution.
- No migration, flag activation or frontend changes. Existing process-local draft registry limitations remain. Endpoint registration and HTTP boundary tests accompany existing real SQL service tests. Live authenticated HTTP/browser and production deployment validation remain separate gates.

## CI follow-up
Workflow 49245902168 / job 151503626642: build passed; 303/304 tests passed, zero skipped. Existing export SQL test deadlocked while reading sys.all_objects during parallel database fixture activity. Replace its system catalog row generator with deterministic VALUES cross joins yielding the same 1..1200 test rows; preserve all assertions, filters and export limits. No production query changes, retry masking, or test disabling. Exact-head full CI must pass before merge; the observed deadlock is consistent with shared catalog contention, not independently reproduced.
