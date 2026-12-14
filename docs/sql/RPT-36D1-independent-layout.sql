-- Additive, rerunnable; run on report metadata database after RPT-35C3.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.IndependentReportDesign',N'U') IS NULL
    THROW 51000, 'Report metadata database with RPT-35C3 required.', 1;
IF OBJECT_ID(N'dbo.IndependentReportLayout',N'U') IS NULL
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
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentReportLayout') AND name=N'IX_IndependentReportLayout_ReportDesignGuid')
    CREATE UNIQUE INDEX IX_IndependentReportLayout_ReportDesignGuid ON dbo.IndependentReportLayout(ReportDesignGuid);
COMMIT TRANSACTION;
