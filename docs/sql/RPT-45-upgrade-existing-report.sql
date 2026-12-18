-- RPT-45: SQL Server upgrade for an existing report metadata database.
-- Take a backup and test on a restored copy before changing the live database.
-- Default is inventory only. Set the exact database name and @Apply=1 to apply.
-- NOT an EF migration or history baseline. Never run on Identity/source catalogs.
-- Includes the existing additive RPT-04/06B/08/09/10/12/17/31B..36E6b scripts.

SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @ExpectedDatabase sysname = N'ASD_Report';
DECLARE @Apply bit = 0;

IF DB_NAME() <> @ExpectedDatabase OR DB_NAME() IN (N'master',N'msdb',N'model',N'tempdb')
    THROW 51450, 'Select the exact existing REPORT METADATA database.', 1;
IF @@TRANCOUNT <> 0
    THROW 51451, 'Run this upgrade in a fresh session without an open transaction.', 1;

DECLARE @Tables table (Name sysname NOT NULL PRIMARY KEY, LegacyRequired bit NOT NULL);
INSERT INTO @Tables (Name,LegacyRequired) VALUES
    (N'ConditionGroup',1),
    (N'Field',1),
    (N'Operator',1),
    (N'Report',1),
    (N'ReportCategory',1),
    (N'ReportField',1),
    (N'ReportTable',1),
    (N'SqlDatabase',1),
    (N'Table',1),
    (N'TableRelation',1),
    (N'Permission',0),
    (N'CustomQuerySource',0),
    (N'CustomQueryRevision',0),
    (N'QueryReportDesign',0),
    (N'ComposedReportDesign',0),
    (N'ReportParameterProfile',0),
    (N'IndependentReportDesign',0),
    (N'IndependentReportDataset',0),
    (N'IndependentReportLayout',0),
    (N'IndependentExportJob',0);

SELECT DB_NAME() AS DatabaseName, Name AS TableName, LegacyRequired,
       CASE WHEN OBJECT_ID(N'dbo.'+QUOTENAME(Name),N'U') IS NULL THEN N'MISSING' ELSE N'EXISTS' END AS TableState
FROM @Tables ORDER BY LegacyRequired DESC,Name;

IF @Apply = 0 RETURN;
IF EXISTS (SELECT 1 FROM @Tables WHERE LegacyRequired=1 AND OBJECT_ID(N'dbo.'+QUOTENAME(Name),N'U') IS NULL)
    THROW 51452, 'Legacy report metadata tables missing; inspect the inventory before upgrading.', 1;

BEGIN TRY
    BEGIN TRANSACTION;

    -- RPT-04-permission.sql
    EXEC sys.sp_executesql N'-- Run ONLY against the REPORT METADATA database (not a source catalog).
-- Additive, rerunnable, no deletion of existing rows.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N''dbo.Field'', N''U'') IS NULL
    THROW 51000, ''Report metadata Field table is missing. Check the database.'', 1;
IF OBJECT_ID(N''dbo.Permission'', N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.Permission (
        GUID uniqueidentifier NOT NULL,
        FieldGUID uniqueidentifier NOT NULL,
        RoleGUID uniqueidentifier NULL,
        OrglocationGUID uniqueidentifier NOT NULL,
        Created datetime2 NOT NULL,
        CreatedBy uniqueidentifier NOT NULL,
        CreatedByIP nvarchar(256) NOT NULL,
        LastModified datetime2 NOT NULL,
        LastModifiedBy uniqueidentifier NOT NULL,
        LastModifiedByIP nvarchar(256) NOT NULL,
        Deleted datetime2 NULL,
        DeletedBy uniqueidentifier NULL,
        DeletedByIP nvarchar(256) NULL,
        IsDelete bit NOT NULL,
        CONSTRAINT PK_ReportPermission PRIMARY KEY (GUID),
        CONSTRAINT FK_ReportPermission_Field FOREIGN KEY (FieldGUID) REFERENCES dbo.Field(GUID)
    );
END;
IF EXISTS (
    SELECT 1 FROM (VALUES (''GUID''),(''FieldGUID''),(''RoleGUID''),(''OrglocationGUID''),(''Created''),(''CreatedBy''),(''CreatedByIP''),
    (''LastModified''),(''LastModifiedBy''),(''LastModifiedByIP''),(''Deleted''),(''DeletedBy''),(''DeletedByIP''),(''IsDelete'')) c(Name)
    WHERE COL_LENGTH(''dbo.Permission'',c.Name) IS NULL
)
    THROW 51001, ''Existing Permission schema differs; reconcile before continuing.'', 1;
IF EXISTS (
    SELECT RoleGUID,FieldGUID,OrglocationGUID FROM dbo.Permission
    WHERE IsDelete=0 AND RoleGUID IS NOT NULL
    GROUP BY RoleGUID,FieldGUID,OrglocationGUID HAVING COUNT(*)>1
)
    THROW 51002, ''Duplicate active grants exist. Review them before creating unique index.'', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.Permission'') AND name=N''UX_Permission_ActiveRoleFieldOrg'')
    CREATE UNIQUE INDEX UX_Permission_ActiveRoleFieldOrg ON dbo.Permission(RoleGUID,FieldGUID,OrglocationGUID)
    WHERE IsDelete=0 AND RoleGUID IS NOT NULL;
COMMIT TRANSACTION;';

    -- RPT-06B-output-columns.sql
    EXEC sys.sp_executesql N'-- Report metadata database ONLY. Includes previous RPT-06A columns if missing.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N''dbo.ReportField'',N''U'') IS NULL OR OBJECT_ID(N''dbo.Report'',N''U'') IS NULL THROW 51000,''Report metadata tables are missing.'',1;
IF COL_LENGTH(''dbo.ReportField'',''OutputMode'') IS NULL ALTER TABLE dbo.ReportField ADD OutputMode nvarchar(32) NULL;
IF COL_LENGTH(''dbo.ReportField'',''OutputLabel'') IS NULL ALTER TABLE dbo.ReportField ADD OutputLabel nvarchar(256) NULL;
IF COL_LENGTH(''dbo.ReportField'',''CaseDefinitionJson'') IS NULL ALTER TABLE dbo.ReportField ADD CaseDefinitionJson nvarchar(max) NULL;
IF COL_LENGTH(''dbo.Report'',''OutputColumnsJson'') IS NULL ALTER TABLE dbo.Report ADD OutputColumnsJson nvarchar(max) NULL;
COMMIT TRANSACTION;';

    -- RPT-08-charts.sql
    EXEC sys.sp_executesql N'-- Run in report metadata database after RPT-06B.
IF COL_LENGTH(''dbo.Report'',''ChartsJson'') IS NULL
    ALTER TABLE dbo.Report ADD ChartsJson nvarchar(max) NULL;';

    -- RPT-09-filters.sql
    EXEC sys.sp_executesql N'-- Run on report metadata database after RPT-08.
IF COL_LENGTH(''dbo.Report'',''FilterDesignJson'') IS NULL
    ALTER TABLE dbo.Report ADD FilterDesignJson nvarchar(max) NULL;';

    -- RPT-10-join-conditions.sql
    EXEC sys.sp_executesql N'-- Execute on report metadata database before deploying.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(''dbo.TableRelation'',''JoinConditionsJson'') IS NULL ALTER TABLE dbo.TableRelation ADD JoinConditionsJson nvarchar(max) NULL;
IF COL_LENGTH(''dbo.ReportTable'',''JoinConditionsJson'') IS NULL ALTER TABLE dbo.ReportTable ADD JoinConditionsJson nvarchar(max) NULL;
COMMIT TRANSACTION;';

    -- RPT-12-designer-settings.sql
    EXEC sys.sp_executesql N'SET XACT_ABORT ON;
IF COL_LENGTH(''dbo.Report'',''DesignerSettingsJson'') IS NULL
    ALTER TABLE dbo.Report ADD DesignerSettingsJson NVARCHAR(MAX) NULL;';

    -- RPT-17-source-system-filters.sql
    EXEC sys.sp_executesql N'SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(''dbo.[Table]'',''EnableSoftDeleteFilter'') IS NULL
    ALTER TABLE dbo.[Table] ADD EnableSoftDeleteFilter BIT NULL;
IF COL_LENGTH(''dbo.[Table]'',''SoftDeleteColumn'') IS NULL
    ALTER TABLE dbo.[Table] ADD SoftDeleteColumn NVARCHAR(128) NULL;
IF COL_LENGTH(''dbo.[Table]'',''EnableOrgLocationFilter'') IS NULL
    ALTER TABLE dbo.[Table] ADD EnableOrgLocationFilter BIT NULL;
IF COL_LENGTH(''dbo.[Table]'',''OrgLocationColumn'') IS NULL
    ALTER TABLE dbo.[Table] ADD OrgLocationColumn NVARCHAR(128) NULL;
COMMIT TRANSACTION;';

    -- RPT-31B-custom-query-storage.sql
    EXEC sys.sp_executesql N'-- Run only against the REPORT METADATA database. Additive, rerunnable.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N''dbo.SqlDatabase'',N''U'') IS NULL OR OBJECT_ID(N''dbo.Report'',N''U'') IS NULL
    THROW 51000, ''Report metadata database required.'', 1;
IF OBJECT_ID(N''dbo.CustomQuerySource'',N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.CustomQuerySource (
        GUID uniqueidentifier NOT NULL,
        Created datetime2 NOT NULL,
        CatalogGuid uniqueidentifier NOT NULL,
        OrganizationGuid uniqueidentifier NOT NULL,
        OwnerRoleGuid uniqueidentifier NOT NULL,
        CurrentVersion int NOT NULL,
        CONSTRAINT PK_CustomQuerySource PRIMARY KEY (GUID),
        CONSTRAINT FK_CustomQuerySource_SqlDatabase_CatalogGuid FOREIGN KEY (CatalogGuid) REFERENCES dbo.SqlDatabase(GUID),
        CONSTRAINT CK_CustomQuerySource_Version CHECK (CurrentVersion >= 1)
    );
END;
IF OBJECT_ID(N''dbo.CustomQueryRevision'',N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.CustomQueryRevision (
        GUID uniqueidentifier NOT NULL,
        Created datetime2 NOT NULL,
        QueryGuid uniqueidentifier NOT NULL,
        Version int NOT NULL,
        AuthorRoleGuid uniqueidentifier NOT NULL,
        DraftJson nvarchar(max) NOT NULL,
        CONSTRAINT PK_CustomQueryRevision PRIMARY KEY (GUID),
        CONSTRAINT FK_CustomQueryRevision_CustomQuerySource_QueryGuid FOREIGN KEY (QueryGuid) REFERENCES dbo.CustomQuerySource(GUID),
        CONSTRAINT CK_CustomQueryRevision_Version CHECK (Version >= 1)
    );
END;
IF EXISTS (
    SELECT 1 FROM (VALUES (''GUID''),(''Created''),(''CatalogGuid''),(''OrganizationGuid''),(''OwnerRoleGuid''),(''CurrentVersion'')) c(Name)
    WHERE COL_LENGTH(''dbo.CustomQuerySource'',c.Name) IS NULL
) OR EXISTS (
    SELECT 1 FROM (VALUES (''GUID''),(''Created''),(''QueryGuid''),(''Version''),(''AuthorRoleGuid''),(''DraftJson'')) c(Name)
    WHERE COL_LENGTH(''dbo.CustomQueryRevision'',c.Name) IS NULL
)
    THROW 51001, ''Existing custom query schema differs; review before continuing.'', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.CustomQuerySource'') AND name=N''IX_CustomQuerySource_CatalogGuid'')
    CREATE INDEX IX_CustomQuerySource_CatalogGuid ON dbo.CustomQuerySource(CatalogGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.CustomQuerySource'') AND name=N''IX_CustomQuerySource_OrganizationGuid_OwnerRoleGuid_CatalogGuid'')
    CREATE INDEX IX_CustomQuerySource_OrganizationGuid_OwnerRoleGuid_CatalogGuid ON dbo.CustomQuerySource(OrganizationGuid,OwnerRoleGuid,CatalogGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.CustomQueryRevision'') AND name=N''IX_CustomQueryRevision_QueryGuid_Version'')
    CREATE UNIQUE INDEX IX_CustomQueryRevision_QueryGuid_Version ON dbo.CustomQueryRevision(QueryGuid,Version);
COMMIT TRANSACTION;';

    -- RPT-32A-query-report-design.sql
    EXEC sys.sp_executesql N'-- Run against report metadata database AFTER RPT-31B. Additive and rerunnable.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N''dbo.CustomQueryRevision'',N''U'') IS NULL OR OBJECT_ID(N''dbo.Report'',N''U'') IS NULL
    THROW 51000, ''Report metadata database with RPT-31B required.'', 1;
IF OBJECT_ID(N''dbo.QueryReportDesign'',N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.QueryReportDesign (
        GUID uniqueidentifier NOT NULL,
        Created datetime2 NOT NULL,
        RevisionGuid uniqueidentifier NOT NULL,
        Name nvarchar(256) NOT NULL,
        SchemaJson nvarchar(max) NOT NULL,
        SelectedOrdinalsJson nvarchar(max) NOT NULL,
        CONSTRAINT PK_QueryReportDesign PRIMARY KEY (GUID),
        CONSTRAINT FK_QueryReportDesign_CustomQueryRevision_RevisionGuid FOREIGN KEY (RevisionGuid) REFERENCES dbo.CustomQueryRevision(GUID)
    );
END;
IF EXISTS (
    SELECT 1 FROM (VALUES (''GUID''),(''Created''),(''RevisionGuid''),(''Name''),(''SchemaJson''),(''SelectedOrdinalsJson'')) c(Name)
    WHERE COL_LENGTH(''dbo.QueryReportDesign'',c.Name) IS NULL
)
    THROW 51001, ''Existing query report schema differs; review before continuing.'', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.QueryReportDesign'') AND name=N''IX_QueryReportDesign_RevisionGuid'')
    CREATE INDEX IX_QueryReportDesign_RevisionGuid ON dbo.QueryReportDesign(RevisionGuid);
COMMIT TRANSACTION;';

    -- RPT-32C3-composed-report-design.sql
    EXEC sys.sp_executesql N'-- Additive, rerunnable; run on report metadata database after RPT-32A.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N''dbo.QueryReportDesign'',N''U'') IS NULL OR OBJECT_ID(N''dbo.CustomQueryRevision'',N''U'') IS NULL OR OBJECT_ID(N''dbo.[Table]'',N''U'') IS NULL
    THROW 51000, ''Report metadata database with RPT-32A required.'', 1;
IF OBJECT_ID(N''dbo.ComposedReportDesign'',N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.ComposedReportDesign (
        GUID uniqueidentifier NOT NULL,
        Created datetime2 NOT NULL,
        Name nvarchar(256) NOT NULL,
        OwnerRoleGuid uniqueidentifier NOT NULL,
        OrganizationGuid uniqueidentifier NOT NULL,
        LeftTableGuid uniqueidentifier NULL,
        RightTableGuid uniqueidentifier NULL,
        LeftRevisionGuid uniqueidentifier NULL,
        RightRevisionGuid uniqueidentifier NULL,
        DefinitionJson nvarchar(max) NOT NULL,
        SchemaJson nvarchar(max) NOT NULL,
        CONSTRAINT PK_ComposedReportDesign PRIMARY KEY (GUID),
        CONSTRAINT FK_ComposedReportDesign_0 FOREIGN KEY (LeftTableGuid) REFERENCES dbo.[Table](GUID),
        CONSTRAINT FK_ComposedReportDesign_1 FOREIGN KEY (RightTableGuid) REFERENCES dbo.[Table](GUID),
        CONSTRAINT FK_ComposedReportDesign_2 FOREIGN KEY (LeftRevisionGuid) REFERENCES dbo.CustomQueryRevision(GUID),
        CONSTRAINT FK_ComposedReportDesign_3 FOREIGN KEY (RightRevisionGuid) REFERENCES dbo.CustomQueryRevision(GUID),
        CONSTRAINT CK_ComposedReportDesign_Left CHECK ((LeftTableGuid IS NOT NULL AND LeftRevisionGuid IS NULL) OR (LeftTableGuid IS NULL AND LeftRevisionGuid IS NOT NULL)),
        CONSTRAINT CK_ComposedReportDesign_Right CHECK ((RightTableGuid IS NOT NULL AND RightRevisionGuid IS NULL) OR (RightTableGuid IS NULL AND RightRevisionGuid IS NOT NULL))
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.ComposedReportDesign'') AND name=N''IX_ComposedReportDesign_OrganizationGuid_OwnerRoleGuid'')
    CREATE INDEX IX_ComposedReportDesign_OrganizationGuid_OwnerRoleGuid ON dbo.ComposedReportDesign(OrganizationGuid, OwnerRoleGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.ComposedReportDesign'') AND name=N''IX_ComposedReportDesign_LeftTableGuid'')
    CREATE INDEX IX_ComposedReportDesign_LeftTableGuid ON dbo.ComposedReportDesign(LeftTableGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.ComposedReportDesign'') AND name=N''IX_ComposedReportDesign_RightTableGuid'')
    CREATE INDEX IX_ComposedReportDesign_RightTableGuid ON dbo.ComposedReportDesign(RightTableGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.ComposedReportDesign'') AND name=N''IX_ComposedReportDesign_LeftRevisionGuid'')
    CREATE INDEX IX_ComposedReportDesign_LeftRevisionGuid ON dbo.ComposedReportDesign(LeftRevisionGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.ComposedReportDesign'') AND name=N''IX_ComposedReportDesign_RightRevisionGuid'')
    CREATE INDEX IX_ComposedReportDesign_RightRevisionGuid ON dbo.ComposedReportDesign(RightRevisionGuid);
COMMIT TRANSACTION;';

    -- RPT-33B1-parameter-profile.sql
    EXEC sys.sp_executesql N'-- Additive, rerunnable; run on the report metadata database after RPT-32C.3.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N''dbo.QueryReportDesign'',N''U'') IS NULL OR OBJECT_ID(N''dbo.ComposedReportDesign'',N''U'') IS NULL
    THROW 51000, ''Report metadata database with RPT-32C.3 required.'', 1;
IF OBJECT_ID(N''dbo.ReportParameterProfile'',N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.ReportParameterProfile (
        GUID uniqueidentifier NOT NULL,
        Created datetime2 NOT NULL,
        Name nvarchar(256) NOT NULL,
        OwnerRoleGuid uniqueidentifier NOT NULL,
        OrganizationGuid uniqueidentifier NOT NULL,
        QueryDesignGuid uniqueidentifier NULL,
        ComposedDesignGuid uniqueidentifier NULL,
        DocumentJson nvarchar(max) NOT NULL,
        CONSTRAINT PK_ReportParameterProfile PRIMARY KEY (GUID),
        CONSTRAINT FK_ReportParameterProfile_Query FOREIGN KEY (QueryDesignGuid) REFERENCES dbo.QueryReportDesign(GUID),
        CONSTRAINT FK_ReportParameterProfile_Composed FOREIGN KEY (ComposedDesignGuid) REFERENCES dbo.ComposedReportDesign(GUID),
        CONSTRAINT CK_ReportParameterProfile_Parent CHECK ((QueryDesignGuid IS NOT NULL AND ComposedDesignGuid IS NULL) OR (QueryDesignGuid IS NULL AND ComposedDesignGuid IS NOT NULL))
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.ReportParameterProfile'') AND name=N''IX_ReportParameterProfile_OrganizationGuid_OwnerRoleGuid'')
    CREATE INDEX IX_ReportParameterProfile_OrganizationGuid_OwnerRoleGuid ON dbo.ReportParameterProfile(OrganizationGuid, OwnerRoleGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.ReportParameterProfile'') AND name=N''IX_ReportParameterProfile_QueryDesignGuid'')
    CREATE INDEX IX_ReportParameterProfile_QueryDesignGuid ON dbo.ReportParameterProfile(QueryDesignGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.ReportParameterProfile'') AND name=N''IX_ReportParameterProfile_ComposedDesignGuid'')
    CREATE INDEX IX_ReportParameterProfile_ComposedDesignGuid ON dbo.ReportParameterProfile(ComposedDesignGuid);
COMMIT TRANSACTION;';

    -- RPT-35C3-independent-report.sql
    EXEC sys.sp_executesql N'-- Additive, rerunnable; run on report metadata database after RPT-33B.1.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N''dbo.SqlDatabase'',N''U'') IS NULL OR OBJECT_ID(N''dbo.QueryReportDesign'',N''U'') IS NULL OR OBJECT_ID(N''dbo.ComposedReportDesign'',N''U'') IS NULL
    THROW 51000, ''Report metadata database with RPT-32C.3 required.'', 1;
IF OBJECT_ID(N''dbo.IndependentReportDesign'',N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.IndependentReportDesign (
        GUID uniqueidentifier NOT NULL PRIMARY KEY,
        Created datetime2 NOT NULL,
        Name nvarchar(256) NOT NULL,
        OwnerRoleGuid uniqueidentifier NOT NULL,
        OrganizationGuid uniqueidentifier NOT NULL,
        CatalogGuid uniqueidentifier NOT NULL,
        IdentityJson nvarchar(max) NOT NULL,
        ParameterJson nvarchar(max) NOT NULL,
        SchemaJson nvarchar(max) NOT NULL,
        CONSTRAINT FK_IndependentReportDesign_Catalog FOREIGN KEY (CatalogGuid) REFERENCES dbo.SqlDatabase(GUID)
    );
END;
IF OBJECT_ID(N''dbo.IndependentReportDataset'',N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.IndependentReportDataset (
        GUID uniqueidentifier NOT NULL PRIMARY KEY,
        Created datetime2 NOT NULL,
        ReportDesignGuid uniqueidentifier NOT NULL,
        DatasetGuid uniqueidentifier NOT NULL,
        Position int NOT NULL,
        QueryDesignGuid uniqueidentifier NULL,
        ComposedDesignGuid uniqueidentifier NULL,
        CONSTRAINT FK_IndependentReportDataset_Parent FOREIGN KEY (ReportDesignGuid) REFERENCES dbo.IndependentReportDesign(GUID),
        CONSTRAINT FK_IndependentReportDataset_Query FOREIGN KEY (QueryDesignGuid) REFERENCES dbo.QueryReportDesign(GUID),
        CONSTRAINT FK_IndependentReportDataset_Composed FOREIGN KEY (ComposedDesignGuid) REFERENCES dbo.ComposedReportDesign(GUID),
        CONSTRAINT CK_IndependentReportDataset_Source CHECK ((QueryDesignGuid IS NOT NULL AND ComposedDesignGuid IS NULL) OR (QueryDesignGuid IS NULL AND ComposedDesignGuid IS NOT NULL)),
        CONSTRAINT CK_IndependentReportDataset_Position CHECK (Position >= 0 AND Position < 8)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentReportDesign'') AND name=N''IX_IndependentReportDesign_OrganizationGuid_OwnerRoleGuid'')
    CREATE INDEX IX_IndependentReportDesign_OrganizationGuid_OwnerRoleGuid ON dbo.IndependentReportDesign(OrganizationGuid, OwnerRoleGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentReportDesign'') AND name=N''IX_IndependentReportDesign_CatalogGuid'')
    CREATE INDEX IX_IndependentReportDesign_CatalogGuid ON dbo.IndependentReportDesign(CatalogGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentReportDataset'') AND name=N''IX_IndependentReportDataset_ReportDesignGuid_DatasetGuid'')
    CREATE UNIQUE INDEX IX_IndependentReportDataset_ReportDesignGuid_DatasetGuid ON dbo.IndependentReportDataset(ReportDesignGuid, DatasetGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentReportDataset'') AND name=N''IX_IndependentReportDataset_ReportDesignGuid_Position'')
    CREATE UNIQUE INDEX IX_IndependentReportDataset_ReportDesignGuid_Position ON dbo.IndependentReportDataset(ReportDesignGuid, Position);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentReportDataset'') AND name=N''IX_IndependentReportDataset_QueryDesignGuid'')
    CREATE INDEX IX_IndependentReportDataset_QueryDesignGuid ON dbo.IndependentReportDataset(QueryDesignGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentReportDataset'') AND name=N''IX_IndependentReportDataset_ComposedDesignGuid'')
    CREATE INDEX IX_IndependentReportDataset_ComposedDesignGuid ON dbo.IndependentReportDataset(ComposedDesignGuid);
COMMIT TRANSACTION;';

    -- RPT-36D1-independent-layout.sql
    EXEC sys.sp_executesql N'-- Additive, rerunnable; run on report metadata database after RPT-35C3.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N''dbo.IndependentReportDesign'',N''U'') IS NULL
    THROW 51000, ''Report metadata database with RPT-35C3 required.'', 1;
IF OBJECT_ID(N''dbo.IndependentReportLayout'',N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.IndependentReportLayout (
        GUID uniqueidentifier NOT NULL PRIMARY KEY,
        Created datetime2 NOT NULL,
        ReportDesignGuid uniqueidentifier NOT NULL,
        RevisionGuid uniqueidentifier NOT NULL,
        SourceStamp nvarchar(64) NOT NULL,
        DocumentJson nvarchar(max) NOT NULL,
        CONSTRAINT FK_IndependentReportLayout_Report FOREIGN KEY (ReportDesignGuid) REFERENCES dbo.IndependentReportDesign(GUID)
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentReportLayout'') AND name=N''IX_IndependentReportLayout_ReportDesignGuid'')
    CREATE UNIQUE INDEX IX_IndependentReportLayout_ReportDesignGuid ON dbo.IndependentReportLayout(ReportDesignGuid);
COMMIT TRANSACTION;';

    -- RPT-36E6b-export-job.sql
    EXEC sys.sp_executesql N'-- Additive, rerunnable; run on report metadata database after RPT-36D1.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N''dbo.IndependentReportDesign'',N''U'') IS NULL OR OBJECT_ID(N''dbo.IndependentReportLayout'',N''U'') IS NULL
    THROW 51000, ''Report metadata database with RPT-36D1 required.'', 1;
IF OBJECT_ID(N''dbo.IndependentExportJob'',N''U'') IS NULL
BEGIN
    CREATE TABLE dbo.IndependentExportJob (
        GUID uniqueidentifier NOT NULL PRIMARY KEY,
        UserGuid uniqueidentifier NOT NULL,
        RoleGuid uniqueidentifier NOT NULL,
        OrganizationGuid uniqueidentifier NOT NULL,
        ReportGuid uniqueidentifier NOT NULL,
        RevisionGuid uniqueidentifier NULL,
        DefinitionStamp nvarchar(64) NOT NULL,
        Format nvarchar(4) NOT NULL,
        IdempotencyKey uniqueidentifier NOT NULL,
        InputsJson nvarchar(max) NOT NULL,
        Fingerprint nvarchar(64) NOT NULL,
        Status nvarchar(16) NOT NULL,
        Revision bigint NOT NULL,
        Attempts int NOT NULL,
        Lease uniqueidentifier NULL,
        LeaseUntilUtcTicks bigint NULL,
        CreatedUtcTicks bigint NOT NULL,
        UpdatedUtcTicks bigint NOT NULL,
        ArtifactLength bigint NULL,
        ArtifactSha256 nvarchar(64) NULL,
        CONSTRAINT CK_IndependentExportJob_State CHECK (Status IN (''Queued'',''Running'',''Succeeded'',''Failed'',''Cancelled'',''Expired'') AND Revision>=1 AND Attempts BETWEEN 0 AND 10),
        CONSTRAINT CK_IndependentExportJob_Lease CHECK ((Status=''Running'' AND Lease IS NOT NULL AND LeaseUntilUtcTicks IS NOT NULL AND LeaseUntilUtcTicks>UpdatedUtcTicks AND Attempts>=1) OR (Status<>''Running'' AND Lease IS NULL AND LeaseUntilUtcTicks IS NULL)),
        CONSTRAINT CK_IndependentExportJob_Artifact CHECK ((Status=''Succeeded'' AND ArtifactLength IS NOT NULL AND ArtifactLength>0 AND ArtifactSha256 IS NOT NULL) OR (Status<>''Succeeded'' AND ArtifactLength IS NULL AND ArtifactSha256 IS NULL)),
        CONSTRAINT CK_IndependentExportJob_Clock CHECK (CreatedUtcTicks>=0 AND UpdatedUtcTicks>=CreatedUtcTicks AND UpdatedUtcTicks<=3155378975999999999),
        CONSTRAINT CK_IndependentExportJob_Format CHECK (Format IN (''csv'',''xlsx'',''pdf''))
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentExportJob'') AND name=N''UX_IndependentExportJob_OwnerKey'')
    CREATE UNIQUE INDEX UX_IndependentExportJob_OwnerKey ON dbo.IndependentExportJob(UserGuid,RoleGuid,OrganizationGuid,IdempotencyKey);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentExportJob'') AND name=N''IX_IndependentExportJob_Queue'')
    CREATE INDEX IX_IndependentExportJob_Queue ON dbo.IndependentExportJob(Status,CreatedUtcTicks,GUID);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentExportJob'') AND name=N''IX_IndependentExportJob_Lease'')
    CREATE INDEX IX_IndependentExportJob_Lease ON dbo.IndependentExportJob(Status,LeaseUntilUtcTicks);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentExportJob'') AND name=N''IX_IndependentExportJob_Retention'')
    CREATE INDEX IX_IndependentExportJob_Retention ON dbo.IndependentExportJob(Status,UpdatedUtcTicks);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N''dbo.IndependentExportJob'') AND name=N''IX_IndependentExportJob_OwnerReportHistory'')
    CREATE INDEX IX_IndependentExportJob_OwnerReportHistory ON dbo.IndependentExportJob(UserGuid,RoleGuid,OrganizationGuid,ReportGuid,CreatedUtcTicks,GUID);
COMMIT TRANSACTION;';

    IF EXISTS (SELECT 1 FROM @Tables WHERE OBJECT_ID(N'dbo.'+QUOTENAME(Name),N'U') IS NULL)
        THROW 51453, 'Upgrade did not create all expected report metadata tables.', 1;
    COMMIT TRANSACTION;
    SELECT DB_NAME() AS DatabaseName,N'UPGRADE COMPLETED' AS Result;
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
