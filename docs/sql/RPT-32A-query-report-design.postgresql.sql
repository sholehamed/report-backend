-- Run against report metadata database AFTER RPT-31B.
BEGIN;
DO $$
BEGIN
    IF to_regclass('"CustomQueryRevision"') IS NULL OR to_regclass('"Report"') IS NULL THEN
        RAISE EXCEPTION 'Report metadata database with RPT-31B required';
    END IF;
END $$;
CREATE TABLE IF NOT EXISTS "QueryReportDesign" (
    "GUID" uuid PRIMARY KEY,
    "Created" timestamp without time zone NOT NULL,
    "RevisionGuid" uuid NOT NULL REFERENCES "CustomQueryRevision" ("GUID") ON DELETE RESTRICT,
    "Name" varchar(256) NOT NULL,
    "SchemaJson" text NOT NULL,
    "SelectedOrdinalsJson" text NOT NULL
);
CREATE INDEX IF NOT EXISTS "IX_QueryReportDesign_RevisionGuid" ON "QueryReportDesign" ("RevisionGuid");
COMMIT;
