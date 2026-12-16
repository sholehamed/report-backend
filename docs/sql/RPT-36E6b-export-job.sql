-- Additive, rerunnable; run on report metadata database after RPT-36D1.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.IndependentReportDesign',N'U') IS NULL OR OBJECT_ID(N'dbo.IndependentReportLayout',N'U') IS NULL
    THROW 51000, 'Report metadata database with RPT-36D1 required.', 1;
IF OBJECT_ID(N'dbo.IndependentExportJob',N'U') IS NULL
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
        CONSTRAINT CK_IndependentExportJob_State CHECK (Status IN ('Queued','Running','Succeeded','Failed','Cancelled','Expired') AND Revision>=1 AND Attempts BETWEEN 0 AND 10),
        CONSTRAINT CK_IndependentExportJob_Lease CHECK ((Status='Running' AND Lease IS NOT NULL AND LeaseUntilUtcTicks IS NOT NULL AND LeaseUntilUtcTicks>UpdatedUtcTicks AND Attempts>=1) OR (Status<>'Running' AND Lease IS NULL AND LeaseUntilUtcTicks IS NULL)),
        CONSTRAINT CK_IndependentExportJob_Artifact CHECK ((Status='Succeeded' AND ArtifactLength IS NOT NULL AND ArtifactLength>0 AND ArtifactSha256 IS NOT NULL) OR (Status<>'Succeeded' AND ArtifactLength IS NULL AND ArtifactSha256 IS NULL)),
        CONSTRAINT CK_IndependentExportJob_Clock CHECK (CreatedUtcTicks>=0 AND UpdatedUtcTicks>=CreatedUtcTicks AND UpdatedUtcTicks<=3155378975999999999),
        CONSTRAINT CK_IndependentExportJob_Format CHECK (Format IN ('csv','xlsx','pdf'))
    );
END;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentExportJob') AND name=N'UX_IndependentExportJob_OwnerKey')
    CREATE UNIQUE INDEX UX_IndependentExportJob_OwnerKey ON dbo.IndependentExportJob(UserGuid,RoleGuid,OrganizationGuid,IdempotencyKey);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentExportJob') AND name=N'IX_IndependentExportJob_Queue')
    CREATE INDEX IX_IndependentExportJob_Queue ON dbo.IndependentExportJob(Status,CreatedUtcTicks,GUID);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentExportJob') AND name=N'IX_IndependentExportJob_Lease')
    CREATE INDEX IX_IndependentExportJob_Lease ON dbo.IndependentExportJob(Status,LeaseUntilUtcTicks);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentExportJob') AND name=N'IX_IndependentExportJob_Retention')
    CREATE INDEX IX_IndependentExportJob_Retention ON dbo.IndependentExportJob(Status,UpdatedUtcTicks);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentExportJob') AND name=N'IX_IndependentExportJob_OwnerReportHistory')
    CREATE INDEX IX_IndependentExportJob_OwnerReportHistory ON dbo.IndependentExportJob(UserGuid,RoleGuid,OrganizationGuid,ReportGuid,CreatedUtcTicks,GUID);
COMMIT TRANSACTION;
