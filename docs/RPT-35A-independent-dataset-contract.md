# RPT-35A — Independent multiple datasets: development contract

## Entry gate and reviewed baseline
RPT-34 delivered slice passed and is closed: backend #69 head c273b1b48617e15fc47f87c91833095374e5470c, workflow 49223892229, 280/280, no skips, merged 62bd8487cfb91dc6ff36dc93e736c143d532cd8b. Frontend #61 head e400cf833de94ba78dd3e1b55f66a8600da080c4, workflows 49224965487 and 49224965484, 118/118 mock, 15/15 real Chrome, 1/1 restricted SQL fixture, paired backend 62bd8487cfb91dc6ff36dc93e736c143d532cd8b; merged cefaedaff9db6a54840c51990adf3e362e2ff034. The deferred RPT-34 items remain explicitly open in RPT-34N and RPT-34N.2; this is not production release certification.

## Existing contracts and invariants
- QueryReportDesignService stores a pinned immutable revision, saved verified schema and selected output ordinals. Read/Preview revalidate metadata and permissions. Existing design GUID identifies its saved design, not a dataset occurrence in a new container.
- ComposedReportDesignService describes a two-source SQL join with local instance GUIDs, explicit keys and projection. Its output is one dataset, not two independent results. Its owner role and organization are server-scoped and schema revalidated.
- ReportParameterContract already binds exact typed targets by dataset GUID, revision GUID and SQL parameter name, supports server-provided organization and returns SQL values keyed by target instance. ReportParameterProfileService currently resolves only query/composition parents and their own catalog. Never silently reinterpret existing bindings or add a new parent kind to those endpoints before implementing explicit resolution.
- Legacy physical Report and existing Query/Composition designs, routes, JSON contracts, field policies, migrations and rendering remain operational. No automatic rewriting of saved definitions. No weakening of scoped compiler, lookup permissions, query analyzer or feature flags.

## Target architecture (proposed v1)
An independent multi-dataset design is a new immutable author-scoped container, not a join, not a merged result set, and not a layout document. Stable semantic identities are used throughout.

Illustrative definition (names are proposed, not implemented HTTP contracts):
```json
{
  "contractVersion": 1,
  "datasets": [
    {"datasetGuid":"<guid-A>", "label":"آمار پروژه‌ها", "sourceKind":"query", "designGuid":"<saved-query-design>"},
    {"datasetGuid":"<guid-B>", "label":"نتایج آزمایش‌ها", "sourceKind":"composition", "designGuid":"<saved-composition-design>"}
  ],
  "parameters": {"contractVersion":1,"parameters":[]}
}
```
- DatasetGuid is a stable nonempty GUID for an occurrence, unique per container; it is not the source design ID. The same saved design may appear twice with independent inputs. Label is nonblank, trimmed, <=256 characters; duplicate labels rejected case-insensitively for usability. Order is the list order. SourceKind is an explicit discriminator; designGuid is a nonempty saved reference. Resolve all references under current authorization and reject missing, wrong-kind, stale or ambiguous sources. Never accept client SQL, connection strings, physical names or trusted metadata. Persist only immutable definitions, source identity/schema snapshot and ownership; never persist runtime samples or rows.
- Initial accepted sources: existing saved Query design; then saved Composition design (one output). Pin query revision and verify selected output schema; composition retains both pinned source identities and its projection schema. Table/legacy physical report adapter is a separate subsequent slice, not a raw table execution bypass. Legacy design may be represented as one default dataset by a non-mutating adapter; preserve existing report paths and IDs. No direct arbitrary SQL/VIEW expansion.
- Initial authoring scope: one catalog across all resolved sources, same server-owned current role/organization. This is a conservative v1 choice, not a permanent cross-catalog restriction. Verify composition table and query sources belong to that catalog. No cross-catalog lookup or implicit shared snapshot. A saved design that no longer resolves must fail closed.

## Parameter mapping and target identity
- A logical dataset occurrence and a parameter target instance are distinct. Query occurrence has one target instance (datasetGuid itself); composition occurrence may have multiple SQL target instances. Generate and persist stable unique target instance GUIDs for each composition side, mapped to (outer datasetGuid, original inner instanceGuid). The mapping is server-resolved/verified against the immutable composition definition; never trust a client-supplied target list or infer targets by labels.
- Reuse ReportParameterContract and typed target resolution; normalized SQL parameter names and pinned revision IDs retain their existing semantics. One shared parameter can bind to targets across different datasets when types/cardinality agree. SQL parameter names may differ, and equal names across occurrences must remain independent. System values originate only from server context. All required user targets bound exactly once; reject duplicate, forged, stale or cross-container binding. Optional values follow existing explicit null semantics.
- Do not use the outer container GUID as every target ID. For execution map bound values back to the existing query input dictionary or composition Left/Right dictionaries. Validate graph and dynamic membership once against the complete resolved target set before execution, reusing lookup services under the same catalog; no bypass via a per-dataset input dictionary sent by the client.
- RPT-35 initial pure contract slice covers single-value SQL bindings and free/manual/system sources. Dynamic lookup requirements, shared lookup DAG and legacy filter bindings must be wired through their existing verification services in later slices, not silently treated as free inputs. Do not promise full RPT-34 profile portability before the integration tests pass.

## Execution and result boundaries
- Independent preview: sequential server-side execution initially, no EF DbContext parallel use. No implicit join, union, row alignment, dataset-to-dataset row injection or concurrent snapshot promise. Explicit inter-dataset result dependencies, DAG scheduling and consistent transactional snapshots deferred until a separate reviewed contract. Parameter cascading DAG is distinct and remains supported where verified.
- Initial proposed limits: 1–8 datasets, <=64 projected columns per dataset, <=200 total resolved targets, <=100 report parameters, <=16 dynamic sources after integration, <=100 preview rows per dataset and <=800 total. One linked 25-second overall execution budget plus existing lower-level caps; cancellation must reach every downstream operation. Tune only with measured performance. Document size <=1 MB. Reject invalid request before database execution; authorization/schema/membership preflight all datasets before any result is returned.
- Preview results keyed by datasetGuid with semantic labels, ordered per-dataset columns, rows, hasMore and status; explicit preview limit. No SQL or physical identifiers in user-facing metadata. Output columns identified by datasetGuid + verified projected ordinal, never by label alone; downstream widgets bind independently. No shared result caching in v1; HTTP no-store, same scoped authorization on list/open/validate/preview.
- Fail closed: invalid scope, forged bindings or denied source rejects the whole request with a safe message; no partial unauthorized data or detailed SQL exception. For initial preview, fail the whole operation on drift, timeout or execution failure and return a safe dataset-scoped diagnostic only after author scope is proven. Later partial success requires explicit policy and testing. No background job or production execution path in this design slice.

## Delivery sequence / gates
| Slice | Work | Acceptance |
|---|---|---|
| 35A | Design contract, inventory and explicit decisions | Reviewed docs, existing CI green; no production behavior change |
| 35B | Pure versioned dataset definition and target identity contract | Duplicate/missing IDs, invalid source discriminator, bounded counts, immutable copy, exact target remapping, same-source occurrence isolation |
| 35C | Server-owned saved source resolution, scope, schema and persistence | Feature flag default false; migration reviewed; role/org/catalog/revision forgery and drift fail closed; immutable definitions; legacy unchanged |
| 35D | Shared typed parameter binder and existing execution adapter | One value maps to different SQL parameter names in two independent queries; no name collision; required/system/null checks; shared budget and cancellation |
| 35E | Dynamic lookup and composition integration | Reuse RPT-34 verified membership, cascade graph and no-store; composition target routing verified; scoped table/legacy adapter only through established compiler |
| 35F | Semantic author UI / preview dataset selector | Reuse DropdownComponent and DateInputComponent, Persian RTL, no raw DB identifiers; stable reorder/remove with binding validation, clear dataset-specific errors |
| 35G | Real SQL/HTTP/Chrome acceptance and closure | Two independent datasets with distinct rows/columns, one shared parameter, repeated source instances, unauthorized/forged/stale/canceled requests, preserved prior RPT-34 and legacy tests |

The sequence is an initial implementation plan, not completed functionality. Split any oversized slice. Before adding APIs, publish concrete request/result DTOs and feature flags; before persistence, review FK/reference integrity and migration/rollback. Before enabling production, measure resource usage and complete UX/load/security review. The previous RPT-34 workflows stay mandatory for each affected frontend/backend revision.
