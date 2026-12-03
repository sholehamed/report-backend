# RPT-04A — persistent role/field grants

Use existing Permission entity and external Identity role GUID. No local user/role entities or new authentication logic. SQL Server metadata database: if the Permission table or uniqueness index is absent, run docs/sql/RPT-04-permission.sql in the report metadata database only. The script is additive and detects duplicate existing grants; do not run on source catalogs. No EF migration generated because the repository snapshot is older than the deployed model and automatic migration is disabled.

Role-wide grants use Guid.Empty in the existing OrglocationGUID column; this is an explicit storage convention, not an organization resolution. Existing non-empty organization-specific rows are not modified. Verify existing database schema and any extra constraints before running. Only active fields of the specified active catalog can be changed. Revocation is soft deletion. Unique filtered index prevents duplicate active role/field/scope grants. Changes use delta (not wholesale replacement), one EF SaveChanges. Concurrent disjoint changes are preserved; concurrent contradictory changes to the same field are last successful operation, duplicate grant may require refresh/retry. Server does not verify that the external Role GUID exists; roles are fetched by frontend from Identity.

GET /Report/Permission/Scope/{roleGuid}/{sqlDatabaseGuid}
PUT /Report/Permission/Scope with {roleGuid,sqlDatabaseGuid,grantFieldGuids,revokeFieldGuids}.
Returns {roleGuid,sqlDatabaseGuid,grants:[{fieldGuid,tableGuid}]}.

Administration relies on the existing gateway authorization model; ensure these routes are restricted to permission administrators before exposure. This step does not enforce grants in the report designer/compiler/execution: real mapping of active Identity membership gkey to RoleGUID is unverified. No production access guarantee. Next step connects that verified mapping, filters designer metadata, validates all selected and condition fields before executing a report, and tests revocation. No mock Report data.

Manual: as demo-admin select one role/catalog, expand tables, grant fields, save, reload. Switch roles/catalogs and verify isolation, filter only granted tables before expansion, revoke one and save. Inspect Permission records (including IsDelete), ensure unrelated roles/catalogs remain unchanged.
