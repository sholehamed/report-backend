-- Additive, rerunnable; run on report metadata database after RPT-35C3.
BEGIN;
DO $$
BEGIN
    IF to_regclass('"IndependentReportDesign"') IS NULL THEN
        RAISE EXCEPTION 'Report metadata database with RPT-35C3 required';
    END IF;
END $$;
CREATE TABLE IF NOT EXISTS "IndependentReportLayout" (
    "GUID" uuid PRIMARY KEY,
    "Created" timestamp without time zone NOT NULL,
    "ReportDesignGuid" uuid NOT NULL REFERENCES "IndependentReportDesign" ("GUID") ON DELETE RESTRICT,
    "RevisionGuid" uuid NOT NULL,
    "SourceStamp" varchar(64) NOT NULL,
    "DocumentJson" text NOT NULL
);
CREATE UNIQUE INDEX IF NOT EXISTS "IX_IndependentReportLayout_ReportDesignGuid" ON "IndependentReportLayout" ("ReportDesignGuid");
COMMIT;
