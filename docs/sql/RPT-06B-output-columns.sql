-- Report metadata database ONLY. Includes previous RPT-06A columns if missing.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'dbo.ReportField',N'U') IS NULL OR OBJECT_ID(N'dbo.Report',N'U') IS NULL THROW 51000,'Report metadata tables are missing.',1;
IF COL_LENGTH('dbo.ReportField','OutputMode') IS NULL ALTER TABLE dbo.ReportField ADD OutputMode nvarchar(32) NULL;
IF COL_LENGTH('dbo.ReportField','OutputLabel') IS NULL ALTER TABLE dbo.ReportField ADD OutputLabel nvarchar(256) NULL;
IF COL_LENGTH('dbo.ReportField','CaseDefinitionJson') IS NULL ALTER TABLE dbo.ReportField ADD CaseDefinitionJson nvarchar(max) NULL;
IF COL_LENGTH('dbo.Report','OutputColumnsJson') IS NULL ALTER TABLE dbo.Report ADD OutputColumnsJson nvarchar(max) NULL;
COMMIT TRANSACTION;
