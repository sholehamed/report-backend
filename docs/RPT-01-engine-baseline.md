# RPT-01A — Report execution baseline

No migration, source database modification or endpoint/DTO changes. Existing report data remains intact.

- Count is executed in SQL Server, page rows only are materialized, and both results are read in one round trip.
- PageNumber now reflects the requested page instead of PageSize.
- Root table has an explicit alias, including in joins and conditions. Identifiers are escaped; active field metadata is loaded in one query and ordered within its source.
- No selected fields and invalid join paths fail explicitly.
- SQL Server integration test runs against a disposable container and verifies count, empty results and past-last page. The test uses fixture predicates; it does not prove automatic ORG/IsDeleted handling.
- Existing condition value compilation, role restrictions, automatic ORG/IsDeleted, explicit stable sort, grouping and CASE remain separate work. Existing reports with custom expressions are not altered in this increment. Do not treat this branch as production security hardening.
- Existing GetRelation/GetTableConfig procedures are not replaced.

Manual acceptance: run the backend on the same configuration/database as before, then open an existing report containing at least 12 rows in the mock frontend. Compare page 1, page 2, page size and total count. Test a report with a related table and a root-table condition. Existing output aliases remain unchanged. Table or view registration still uses the existing metadata form. No change to Identity.
