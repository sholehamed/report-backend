-- Run only against the REPORT METADATA database. Additive, rerunnable.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.SqlDatabase',N'U') IS NULL OR OBJECT_ID(N'dbo.Report',N'U') IS NULL
    THROW 51000, 'Report metadata database required.', 1;
IF OBJECT_ID(N'dbo.CustomQuerySource',N'U') IS NULL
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
IF OBJECT_ID(N'dbo.CustomQueryRevision',N'U') IS NULL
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
    SELECT 1 FROM (VALUES ('GUID'),('Created'),('CatalogGuid'),('OrganizationGuid'),('OwnerRoleGuid'),('CurrentVersion')) c(Name)
    WHERE COL_LENGTH('dbo.CustomQuerySource',c.Name) IS NULL
) OR EXISTS (
    SELECT 1 FROM (VALUES ('GUID'),('Created'),('QueryGuid'),('Version'),('AuthorRoleGuid'),('DraftJson')) c(Name)
    WHERE COL_LENGTH('dbo.CustomQueryRevision',c.Name) IS NULL
)
    THROW 51001, 'Existing custom query schema differs; review before continuing.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.CustomQuerySource') AND name=N'IX_CustomQuerySource_CatalogGuid')
    CREATE INDEX IX_CustomQuerySource_CatalogGuid ON dbo.CustomQuerySource(CatalogGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.CustomQuerySource') AND name=N'IX_CustomQuerySource_OrganizationGuid_OwnerRoleGuid_CatalogGuid')
    CREATE INDEX IX_CustomQuerySource_OrganizationGuid_OwnerRoleGuid_CatalogGuid ON dbo.CustomQuerySource(OrganizationGuid,OwnerRoleGuid,CatalogGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.CustomQueryRevision') AND name=N'IX_CustomQueryRevision_QueryGuid_Version')
    CREATE UNIQUE INDEX IX_CustomQueryRevision_QueryGuid_Version ON dbo.CustomQueryRevision(QueryGuid,Version);
COMMIT TRANSACTION;
