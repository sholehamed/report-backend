-- Run against report metadata database AFTER RPT-31B. Additive and rerunnable.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.CustomQueryRevision',N'U') IS NULL OR OBJECT_ID(N'dbo.Report',N'U') IS NULL
    THROW 51000, 'Report metadata database with RPT-31B required.', 1;
IF OBJECT_ID(N'dbo.QueryReportDesign',N'U') IS NULL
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
    SELECT 1 FROM (VALUES ('GUID'),('Created'),('RevisionGuid'),('Name'),('SchemaJson'),('SelectedOrdinalsJson')) c(Name)
    WHERE COL_LENGTH('dbo.QueryReportDesign',c.Name) IS NULL
)
    THROW 51001, 'Existing query report schema differs; review before continuing.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.QueryReportDesign') AND name=N'IX_QueryReportDesign_RevisionGuid')
    CREATE INDEX IX_QueryReportDesign_RevisionGuid ON dbo.QueryReportDesign(RevisionGuid);
COMMIT TRANSACTION;
