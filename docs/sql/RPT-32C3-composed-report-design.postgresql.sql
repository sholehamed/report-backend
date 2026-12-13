-- Additive, rerunnable; run on report metadata database after RPT-32A.
BEGIN;
DO $$
BEGIN
    IF to_regclass('"QueryReportDesign"') IS NULL OR to_regclass('"CustomQueryRevision"') IS NULL OR to_regclass('"Table"') IS NULL THEN
        RAISE EXCEPTION 'Report metadata database with RPT-32A required';
    END IF;
END $$;
CREATE TABLE IF NOT EXISTS "ComposedReportDesign" (
    "GUID" uuid PRIMARY KEY,
    "Created" timestamp without time zone NOT NULL,
    "Name" varchar(256) NOT NULL,
    "OwnerRoleGuid" uuid NOT NULL,
    "OrganizationGuid" uuid NOT NULL,
    "LeftTableGuid" uuid NULL REFERENCES "Table" ("GUID") ON DELETE RESTRICT,
    "RightTableGuid" uuid NULL REFERENCES "Table" ("GUID") ON DELETE RESTRICT,
    "LeftRevisionGuid" uuid NULL REFERENCES "CustomQueryRevision" ("GUID") ON DELETE RESTRICT,
    "RightRevisionGuid" uuid NULL REFERENCES "CustomQueryRevision" ("GUID") ON DELETE RESTRICT,
    "DefinitionJson" text NOT NULL,
    "SchemaJson" text NOT NULL,
    CONSTRAINT "CK_ComposedReportDesign_Left" CHECK (("LeftTableGuid" IS NOT NULL AND "LeftRevisionGuid" IS NULL) OR ("LeftTableGuid" IS NULL AND "LeftRevisionGuid" IS NOT NULL)),
    CONSTRAINT "CK_ComposedReportDesign_Right" CHECK (("RightTableGuid" IS NOT NULL AND "RightRevisionGuid" IS NULL) OR ("RightTableGuid" IS NULL AND "RightRevisionGuid" IS NOT NULL))
);
CREATE INDEX IF NOT EXISTS "IX_ComposedReportDesign_OrganizationGuid_OwnerRoleGuid" ON "ComposedReportDesign" ("OrganizationGuid", "OwnerRoleGuid");
CREATE INDEX IF NOT EXISTS "IX_ComposedReportDesign_LeftTableGuid" ON "ComposedReportDesign" ("LeftTableGuid");
CREATE INDEX IF NOT EXISTS "IX_ComposedReportDesign_RightTableGuid" ON "ComposedReportDesign" ("RightTableGuid");
CREATE INDEX IF NOT EXISTS "IX_ComposedReportDesign_LeftRevisionGuid" ON "ComposedReportDesign" ("LeftRevisionGuid");
CREATE INDEX IF NOT EXISTS "IX_ComposedReportDesign_RightRevisionGuid" ON "ComposedReportDesign" ("RightRevisionGuid");
COMMIT;
