SET XACT_ABORT ON;
IF COL_LENGTH('dbo.Report','DesignerSettingsJson') IS NULL
    ALTER TABLE dbo.Report ADD DesignerSettingsJson NVARCHAR(MAX) NULL;
