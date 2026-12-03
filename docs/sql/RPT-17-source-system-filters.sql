SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.[Table]','EnableSoftDeleteFilter') IS NULL
    ALTER TABLE dbo.[Table] ADD EnableSoftDeleteFilter BIT NULL;
IF COL_LENGTH('dbo.[Table]','SoftDeleteColumn') IS NULL
    ALTER TABLE dbo.[Table] ADD SoftDeleteColumn NVARCHAR(128) NULL;
IF COL_LENGTH('dbo.[Table]','EnableOrgLocationFilter') IS NULL
    ALTER TABLE dbo.[Table] ADD EnableOrgLocationFilter BIT NULL;
IF COL_LENGTH('dbo.[Table]','OrgLocationColumn') IS NULL
    ALTER TABLE dbo.[Table] ADD OrgLocationColumn NVARCHAR(128) NULL;
COMMIT TRANSACTION;
