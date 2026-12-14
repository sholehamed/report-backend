# RPT-35F.4 — Generated NSwag document verification
RPT-35F.3 (#83) merged at 110054b970732f8e653bebbd9f3c6d1e923d5e5f after exact-head workflow 49251110601/job 151521123410: build succeeded; 306 passed, zero failed/skipped.

- Extract the existing ApiExplorer/NSwag registration into a reusable service extension with the same processors, security definition and title, used by production registration and an isolated Kestrel test.
- Generate the real NSwag OpenAPI document in the test host with report endpoints; inspect all ten independent POST operations, JSON request body, success and error schemas, and representative semantic fields. Verify trusted routing/identity fields are absent from authoring inputs and a legacy endpoint is still present.
- The production Swagger UI currently references the checked-in static wwwroot/api/specification.json. This increment does not overwrite that artifact or change production middleware; refreshing the static artifact using the verified generator is a separate release concern. No runtime authorization, flags, database, packages or frontend changes.
- Exact-head CI is required. Next: scoped real SQL/HTTP journey and Angular authoring integration.
