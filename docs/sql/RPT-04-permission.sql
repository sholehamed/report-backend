-- Run ONLY against the REPORT METADATA database (not a source catalog).
-- Additive, rerunnable, no deletion of existing rows.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.Field', N'U') IS NULL
    THROW 51000, 'Report metadata Field table is missing. Check the database.', 1;
IF OBJECT_ID(N'dbo.Permission', N'U') IS NULL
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
    SELECT 1 FROM (VALUES ('GUID'),('FieldGUID'),('RoleGUID'),('OrglocationGUID'),('Created'),('CreatedBy'),('CreatedByIP'),
    ('LastModified'),('LastModifiedBy'),('LastModifiedByIP'),('Deleted'),('DeletedBy'),('DeletedByIP'),('IsDelete')) c(Name)
    WHERE COL_LENGTH('dbo.Permission',c.Name) IS NULL
)
    THROW 51001, 'Existing Permission schema differs; reconcile before continuing.', 1;
IF EXISTS (
    SELECT RoleGUID,FieldGUID,OrglocationGUID FROM dbo.Permission
    WHERE IsDelete=0 AND RoleGUID IS NOT NULL
    GROUP BY RoleGUID,FieldGUID,OrglocationGUID HAVING COUNT(*)>1
)
    THROW 51002, 'Duplicate active grants exist. Review them before creating unique index.', 1;
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.Permission') AND name=N'UX_Permission_ActiveRoleFieldOrg')
    CREATE UNIQUE INDEX UX_Permission_ActiveRoleFieldOrg ON dbo.Permission(RoleGUID,FieldGUID,OrglocationGUID)
    WHERE IsDelete=0 AND RoleGUID IS NOT NULL;
COMMIT TRANSACTION;
