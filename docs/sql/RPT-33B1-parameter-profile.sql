-- Additive, rerunnable; run on the report metadata database after RPT-32C.3.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.QueryReportDesign',N'U') IS NULL OR OBJECT_ID(N'dbo.ComposedReportDesign',N'U') IS NULL
    THROW 51000, 'Report metadata database with RPT-32C.3 required.', 1;
IF OBJECT_ID(N'dbo.ReportParameterProfile',N'U') IS NULL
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
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ReportParameterProfile') AND name=N'IX_ReportParameterProfile_OrganizationGuid_OwnerRoleGuid')
    CREATE INDEX IX_ReportParameterProfile_OrganizationGuid_OwnerRoleGuid ON dbo.ReportParameterProfile(OrganizationGuid, OwnerRoleGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ReportParameterProfile') AND name=N'IX_ReportParameterProfile_QueryDesignGuid')
    CREATE INDEX IX_ReportParameterProfile_QueryDesignGuid ON dbo.ReportParameterProfile(QueryDesignGuid);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.ReportParameterProfile') AND name=N'IX_ReportParameterProfile_ComposedDesignGuid')
    CREATE INDEX IX_ReportParameterProfile_ComposedDesignGuid ON dbo.ReportParameterProfile(ComposedDesignGuid);
COMMIT TRANSACTION;
