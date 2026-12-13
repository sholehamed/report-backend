-- Additive, rerunnable; run on the report metadata database after RPT-32C.3.
BEGIN;
DO $$
BEGIN
    IF to_regclass('"QueryReportDesign"') IS NULL OR to_regclass('"ComposedReportDesign"') IS NULL THEN
        RAISE EXCEPTION 'Report metadata database with RPT-32C.3 required';
    END IF;
END $$;
CREATE TABLE IF NOT EXISTS "ReportParameterProfile" (
    "GUID" uuid PRIMARY KEY,
    "Created" timestamp without time zone NOT NULL,
    "Name" varchar(256) NOT NULL,
    "OwnerRoleGuid" uuid NOT NULL,
    "OrganizationGuid" uuid NOT NULL,
    "QueryDesignGuid" uuid NULL REFERENCES "QueryReportDesign" ("GUID") ON DELETE RESTRICT,
    "ComposedDesignGuid" uuid NULL REFERENCES "ComposedReportDesign" ("GUID") ON DELETE RESTRICT,
    "DocumentJson" text NOT NULL,
    CONSTRAINT "CK_ReportParameterProfile_Parent" CHECK (("QueryDesignGuid" IS NOT NULL AND "ComposedDesignGuid" IS NULL) OR ("QueryDesignGuid" IS NULL AND "ComposedDesignGuid" IS NOT NULL))
);
CREATE INDEX IF NOT EXISTS "IX_ReportParameterProfile_OrganizationGuid_OwnerRoleGuid" ON "ReportParameterProfile" ("OrganizationGuid", "OwnerRoleGuid");
CREATE INDEX IF NOT EXISTS "IX_ReportParameterProfile_QueryDesignGuid" ON "ReportParameterProfile" ("QueryDesignGuid");
CREATE INDEX IF NOT EXISTS "IX_ReportParameterProfile_ComposedDesignGuid" ON "ReportParameterProfile" ("ComposedDesignGuid");
COMMIT;
