# RPT-19 — Advanced relationship engine

## Contract
The existing per-report relation mode remains `inner` or `left`. A related selection is attached to an individual join instance, never to the global source definition.
- No limit: normal INNER/LEFT JOIN.
- Positive limit (1–1000): CROSS/OUTER APPLY respectively.
- Sort: 1–10 distinct destination report fields, with asc/desc direction; required for a limit.
- Conditions: up to 40 extra AND predicates on authorized report fields from the two connected instances; may compare two sides or use typed values. Existing registered predicates and mandatory source policies are retained.
- Primary-key columns are appended as ascending tie-breakers when present. Views or tables without a known key require user-supplied unique ordering for deterministic results.
- All predicates are applied within the correlated selection before TOP. Output filters remain in their existing scope.

## API (semantic IDs only)
GET /Report/Report/Designer/RelatedSelection/{reportGuid}/{joinGuid}
PUT /Report/Report/Designer/RelatedSelection

Example payload (replace placeholders with actual report field and relationship GUIDs):
```json
{
  "reportGuid": "<report GUID>",
  "joinGuid": "<appointment join GUID>",
  "revision": "<revision returned by GET>",
  "selection": {
    "limit": 1,
    "sort": [{"fieldGuid":"<appointment date report field GUID>","direction":"desc"}],
    "conditions": [
      {"fieldGuid":"<person organization report field GUID>","operator":"eq","otherFieldGuid":"<appointment organization report field GUID>","values":null},
      {"fieldGuid":"<appointment type report field GUID>","operator":"eq","values":["NN1050000000960"]},
      {"fieldGuid":"<appointment end date report field GUID>","operator":"isNull","values":[]}
    ]
  }
}
```
Set the existing relation mode to left for the outer variant. A selection with null limit, empty sort and empty conditions clears the advanced selection. A selection with no limit can still add predicates to an ordinary join. All writes require a current graph revision; reload settings after any mutation.

## Compatibility and security
Stored in existing DesignerSettingsJson; no new migration. Existing reports without a selection use the previous JOIN emission path. General layout settings omit the advanced payload to avoid disclosing hidden condition values and preserve it on save. Access to all user-selected sort/condition fields is checked on save, read and query generation. Reparenting a configured relation requires clearing its selection first; deleting/detaching it clears the selection. Registered predicates cannot be removed through this API. Existing soft-delete and organization policies are not changed.

## Acceptance
RelatedSelectionTests compares a generated APPLY fragment with a handwritten SQL Server query against an isolated personnel/appointment/post fixture. Includes missing matches, wrong organization/type, deleted/ended appointments, tied dates, downstream LEFT JOIN, CROSS APPLY, and TOP 2. Negative tests cover ungranted or unrelated fields, invalid limit/direction and backwards-compatible settings. Endpoint name regression includes both new API handlers.

This is an engine/API stage; the designer UI is RPT-20. The SQL fixture is not a full end-to-end execution of the actual customer's catalog. The exact sample's root ISNULL(RecHazfi,0)=0 semantics differ from the existing system bit-column filter (=0); assess nullable legacy soft-delete behavior separately, without relaxing current source restrictions. Organization columns of types other than uniqueidentifier are not accepted as system organization filters; the extra relation equality can use compatible authorized fields, but does not replace tenant isolation.
