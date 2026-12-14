-- Additive, rerunnable; run on report metadata database after RPT-33B.1.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.SqlDatabase',N'U') IS NULL OR OBJECT_ID(N'dbo.QueryReportDesign',N'U') IS NULL OR OBJECT_ID(N'dbo.ComposedReportDesign',N'U') IS NULL
    THROW 51000, 'Report metadata database with RPT-32C.3 required.', 1;
IF OBJECT_ID(N'dbo.IndependentReportDesign',N'U') IS NULL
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
IF OBJECT_ID(N'dbo.IndependentReportDataset',N'U') IS NULL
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
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentReportDesign') AND name=N'IX_IndependentReportDesign_OrganizationGuid_OwnerRoleGuid')
    CREATE INDEX IX_IndependentReportDesign_OrganizationGuid_OwnerRoleGuid ON dbo.IndependentReportDesign(OrganizationGuid, OwnerRoleGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentReportDesign') AND name=N'IX_IndependentReportDesign_CatalogGuid')
    CREATE INDEX IX_IndependentReportDesign_CatalogGuid ON dbo.IndependentReportDesign(CatalogGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentReportDataset') AND name=N'IX_IndependentReportDataset_ReportDesignGuid_DatasetGuid')
    CREATE UNIQUE INDEX IX_IndependentReportDataset_ReportDesignGuid_DatasetGuid ON dbo.IndependentReportDataset(ReportDesignGuid, DatasetGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentReportDataset') AND name=N'IX_IndependentReportDataset_ReportDesignGuid_Position')
    CREATE UNIQUE INDEX IX_IndependentReportDataset_ReportDesignGuid_Position ON dbo.IndependentReportDataset(ReportDesignGuid, Position);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentReportDataset') AND name=N'IX_IndependentReportDataset_QueryDesignGuid')
    CREATE INDEX IX_IndependentReportDataset_QueryDesignGuid ON dbo.IndependentReportDataset(QueryDesignGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentReportDataset') AND name=N'IX_IndependentReportDataset_ComposedDesignGuid')
    CREATE INDEX IX_IndependentReportDataset_ComposedDesignGuid ON dbo.IndependentReportDataset(ComposedDesignGuid);
COMMIT TRANSACTION;
