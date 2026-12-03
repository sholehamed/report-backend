-- Execute on report metadata database before deploying.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.TableRelation','JoinConditionsJson') IS NULL ALTER TABLE dbo.TableRelation ADD JoinConditionsJson nvarchar(max) NULL;
IF COL_LENGTH('dbo.ReportTable','JoinConditionsJson') IS NULL ALTER TABLE dbo.ReportTable ADD JoinConditionsJson nvarchar(max) NULL;
COMMIT TRANSACTION;
