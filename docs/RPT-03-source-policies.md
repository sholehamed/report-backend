# RPT-03 — Table / View and source policies

No migration: actual object type and policy columns are read from SQL Server sys.objects/sys.columns on demand. Registered catalog, schema and name identify an object. No assumed user-entered object type. SQL source inspection endpoint accepts registered catalog GUID and object schema/name, and returns physical columns and primary-key flags. Registration and editing validate that the physical object is visible. SQL Server only, same configured server.

Automatic predicates: for both tables and views exposing these columns, use IsDeleted (or legacy IsDelete) = 0 and OrgLocationGUID = @CurrentOrgLocationGUID. Root predicates use WHERE, joined predicates use ON; saved conditions are separately parenthesized and parameterized. Expected types are bit and uniqueidentifier; mismatches fail explicitly. Views without these exposed columns use their own SQL definition; only use approved views. No implicit org hierarchy expansion or inferred tenant filtering. Existing raw condition expressions outside GETDATE(), @UserGUID and @Username are no longer executable; @UserRoleGUID is explicitly unsupported pending Identity mapping. Preview shows parameter placeholders.

Production: organization from authenticated principal's OrgLocationGUID claim only. Existing Identity gRPC method was an invalid stub. Real claim mapping or role-based Identity integration must be verified before production; missing org stops scoped execution. No header bypass.

Local only: set ASPNETCORE_ENVIRONMENT=Development, Report__EnableDemoOrganization=true, Report__DemoOrganizationGuid=<your test organization GUID> and connect via loopback. This is one fixed local test organization, not a production user/role mapping. Disable outside local test. This does not implement Identity authentication. Existing APIs/migrations otherwise untouched.

Test: select registered source in frontend inspector, verify object type/columns, build report from table and view with mixed organization/deleted rows, compare result to expected. SQL integration tests use isolated disposable SQL Server. Import/catalog enumeration is next; no data imported.
