# RPT-35F.3 — Independent report OpenAPI and transport boundary
RPT-35F.2 (#82) merged at 7cb6c6f1dc5b839214650bd9baaf5a095a823539 after exact-head workflow 49248815430/job 151513406388: build succeeded, 304 passed, zero failed/skipped. Export SQL fixture passed after replacing catalog-dependent row generation.

- Describe each manually parsed POST body with explicit request type and JSON media type in ApiExplorer, plus typed success and safe error responses (400, 413, 415, 500).
- Do not use Accepts metadata: routing content-type matching could return 415 before the existing no-store/error boundary. Documentation-only metadata is translated by a narrowly scoped ApiDescription provider. Existing routes, names, flags and request processing remain unchanged.
- Verify all ten request/response types and required body declarations with the actual endpoint ApiExplorer. Exercise actual HTTP transport for malformed/oversized/non-JSON requests without invoking service operations. Existing SQL fixture continues to cover authoring services.
- No migration, frontend change, or production feature activation. Full authenticated HTTP workflow and paired Angular browser acceptance remain separate gates. Exact-head full CI required before merge.
