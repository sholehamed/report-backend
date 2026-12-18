-- SQL Server; existing REPORT METADATA database only. Additive and rerunnable.
-- Back up/test a restored copy first. No stored secrets or grants are generated.
SET XACT_ABORT ON;
BEGIN TRY
    BEGIN TRANSACTION;
    IF OBJECT_ID(N'dbo.SqlDatabase',N'U') IS NULL OR OBJECT_ID(N'dbo.Report',N'U') IS NULL
        THROW 51460,'Report metadata database required.',1;
    IF OBJECT_ID(N'dbo.CatalogQueryConnection',N'U') IS NULL
    BEGIN
        CREATE TABLE dbo.CatalogQueryConnection (
            CatalogGuid uniqueidentifier NOT NULL,
            DatabaseName nvarchar(256) NOT NULL,
            Server nvarchar(253) NOT NULL,
            Port int NOT NULL,
            Username nvarchar(128) NOT NULL,
            ProtectedPassword nvarchar(2048) NOT NULL,
            TrustServerCertificate bit NOT NULL,
            Version uniqueidentifier NOT NULL,
            UpdatedBy uniqueidentifier NOT NULL,
            UpdatedUtc datetime2 NOT NULL,
            CONSTRAINT PK_CatalogQueryConnection PRIMARY KEY (CatalogGuid),
            CONSTRAINT FK_CatalogQueryConnection_SqlDatabase_CatalogGuid FOREIGN KEY(CatalogGuid) REFERENCES dbo.SqlDatabase(GUID),
            CONSTRAINT CK_CatalogQueryConnection_Port CHECK(Port BETWEEN 1 AND 65535)
        );
    END;
    IF EXISTS(
        SELECT 1 FROM (VALUES(N'CatalogGuid'),(N'DatabaseName'),(N'Server'),(N'Port'),(N'Username'),
         (N'ProtectedPassword'),(N'TrustServerCertificate'),(N'Version'),(N'UpdatedBy'),(N'UpdatedUtc')) AS c(Name)
        WHERE COL_LENGTH(N'dbo.CatalogQueryConnection',c.Name) IS NULL
    ) THROW 51461,'Existing catalog connection schema differs; review before continuing.',1;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
