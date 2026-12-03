# RPT-18 — Semantic diagram interaction
No new database columns or migration. Requires the existing output-column and designer-settings scripts (RPT-06 and RPT-12).

- New designer reports use an explicit empty output document and inactive available fields. Existing reports retain their output selections.
- Designer positions support optional bounded width and height in the existing JSON document.
- Report-local joins can be created or rewired using semantic GUIDs. SQL names, compatible physical data types, source-instance aliases, authorization and catalog scope are resolved server-side. The existing compiler and source filters are reused. Predefined global relations are never modified.
- A delete/detach operation is atomic and only permitted for a leaf that is not referenced by output expressions or filters/conditions. Root removal, cycles, and disconnected persisted nodes are not allowed. Detach returns a semantic draft source for reconnection in the browser.
- A graph revision participates in the existing report concurrency tokens for both manual and automatic relation creation.
- Fixed the duplicate DesignerSources endpoint name without changing either URL.

## Acceptance
1. Run the existing SQL scripts on an older local schema, then start the backend.
2. Create a report; verify available fields exist but no output column is selected.
3. Insert a predefined relationship and a manual relationship; preview inner and left join results with the existing organization and soft-delete policy.
4. Attempt an incompatible key, cross-catalog target, unauthorized field, stale revision, or cycle; each must fail without modifying the report.
5. Attempt to delete a source referenced by a formula/filter or with child joins; it must fail. Remove those dependencies and retry. Detaching a leaf returns its source title and GUID for a browser-only draft.
6. Confirm old report routes, existing outputs and predefined relationships still work.
