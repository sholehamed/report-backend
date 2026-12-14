-- Additive, rerunnable; run on report metadata database after RPT-33B.1.
BEGIN;
DO $$
BEGIN
    IF to_regclass('"SqlDatabase"') IS NULL OR to_regclass('"QueryReportDesign"') IS NULL OR to_regclass('"ComposedReportDesign"') IS NULL THEN
        RAISE EXCEPTION 'Report metadata database with RPT-32C.3 required';
    END IF;
END $$;
CREATE TABLE IF NOT EXISTS "IndependentReportDesign" (
    "GUID" uuid PRIMARY KEY,
    "Created" timestamp without time zone NOT NULL,
    "Name" varchar(256) NOT NULL,
    "OwnerRoleGuid" uuid NOT NULL,
    "OrganizationGuid" uuid NOT NULL,
    "CatalogGuid" uuid NOT NULL REFERENCES "SqlDatabase" ("GUID") ON DELETE RESTRICT,
    "IdentityJson" text NOT NULL,
    "ParameterJson" text NOT NULL,
    "SchemaJson" text NOT NULL
);
CREATE TABLE IF NOT EXISTS "IndependentReportDataset" (
    "GUID" uuid PRIMARY KEY,
    "Created" timestamp without time zone NOT NULL,
    "ReportDesignGuid" uuid NOT NULL REFERENCES "IndependentReportDesign" ("GUID") ON DELETE RESTRICT,
    "DatasetGuid" uuid NOT NULL,
    "Position" integer NOT NULL,
    "QueryDesignGuid" uuid NULL REFERENCES "QueryReportDesign" ("GUID") ON DELETE RESTRICT,
    "ComposedDesignGuid" uuid NULL REFERENCES "ComposedReportDesign" ("GUID") ON DELETE RESTRICT,
    CONSTRAINT "CK_IndependentReportDataset_Source" CHECK (("QueryDesignGuid" IS NOT NULL AND "ComposedDesignGuid" IS NULL) OR ("QueryDesignGuid" IS NULL AND "ComposedDesignGuid" IS NOT NULL)),
    CONSTRAINT "CK_IndependentReportDataset_Position" CHECK ("Position" >= 0 AND "Position" < 8)
);
CREATE INDEX IF NOT EXISTS "IX_IndependentReportDesign_OrganizationGuid_OwnerRoleGuid" ON "IndependentReportDesign" ("OrganizationGuid", "OwnerRoleGuid");
CREATE INDEX IF NOT EXISTS "IX_IndependentReportDesign_CatalogGuid" ON "IndependentReportDesign" ("CatalogGuid");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_IndependentReportDataset_ReportDesignGuid_DatasetGuid" ON "IndependentReportDataset" ("ReportDesignGuid", "DatasetGuid");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_IndependentReportDataset_ReportDesignGuid_Position" ON "IndependentReportDataset" ("ReportDesignGuid", "Position");
CREATE INDEX IF NOT EXISTS "IX_IndependentReportDataset_QueryDesignGuid" ON "IndependentReportDataset" ("QueryDesignGuid");
CREATE INDEX IF NOT EXISTS "IX_IndependentReportDataset_ComposedDesignGuid" ON "IndependentReportDataset" ("ComposedDesignGuid");
COMMIT;
