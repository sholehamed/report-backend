-- Additive, rerunnable; run on report metadata database after RPT-32A.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.QueryReportDesign',N'U') IS NULL OR OBJECT_ID(N'dbo.CustomQueryRevision',N'U') IS NULL OR OBJECT_ID(N'dbo.[Table]',N'U') IS NULL
    THROW 51000, 'Report metadata database with RPT-32A required.', 1;
IF OBJECT_ID(N'dbo.ComposedReportDesign',N'U') IS NULL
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
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ComposedReportDesign') AND name=N'IX_ComposedReportDesign_OrganizationGuid_OwnerRoleGuid')
    CREATE INDEX IX_ComposedReportDesign_OrganizationGuid_OwnerRoleGuid ON dbo.ComposedReportDesign(OrganizationGuid, OwnerRoleGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ComposedReportDesign') AND name=N'IX_ComposedReportDesign_LeftTableGuid')
    CREATE INDEX IX_ComposedReportDesign_LeftTableGuid ON dbo.ComposedReportDesign(LeftTableGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ComposedReportDesign') AND name=N'IX_ComposedReportDesign_RightTableGuid')
    CREATE INDEX IX_ComposedReportDesign_RightTableGuid ON dbo.ComposedReportDesign(RightTableGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ComposedReportDesign') AND name=N'IX_ComposedReportDesign_LeftRevisionGuid')
    CREATE INDEX IX_ComposedReportDesign_LeftRevisionGuid ON dbo.ComposedReportDesign(LeftRevisionGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ComposedReportDesign') AND name=N'IX_ComposedReportDesign_RightRevisionGuid')
    CREATE INDEX IX_ComposedReportDesign_RightRevisionGuid ON dbo.ComposedReportDesign(RightRevisionGuid);
COMMIT TRANSACTION;
