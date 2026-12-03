-- Run in report metadata database after RPT-06B.
IF COL_LENGTH('dbo.Report','ChartsJson') IS NULL
    ALTER TABLE dbo.Report ADD ChartsJson nvarchar(max) NULL;
