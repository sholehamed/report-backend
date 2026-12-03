-- Run on report metadata database after RPT-08.
IF COL_LENGTH('dbo.Report','FilterDesignJson') IS NULL
    ALTER TABLE dbo.Report ADD FilterDesignJson nvarchar(max) NULL;
