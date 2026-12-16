-- Additive, rerunnable; run on report metadata database after RPT-36D1.
BEGIN;
DO $$
BEGIN
    IF to_regclass('"IndependentReportDesign"') IS NULL OR to_regclass('"IndependentReportLayout"') IS NULL THEN
        RAISE EXCEPTION 'Report metadata database with RPT-36D1 required';
    END IF;
END $$;
CREATE TABLE IF NOT EXISTS "IndependentExportJob" (
    "GUID" uuid PRIMARY KEY,
    "UserGuid" uuid NOT NULL,
    "RoleGuid" uuid NOT NULL,
    "OrganizationGuid" uuid NOT NULL,
    "ReportGuid" uuid NOT NULL,
    "RevisionGuid" uuid NULL,
    "DefinitionStamp" varchar(64) NOT NULL,
    "Format" varchar(4) NOT NULL,
    "IdempotencyKey" uuid NOT NULL,
    "InputsJson" text NOT NULL,
    "Fingerprint" varchar(64) NOT NULL,
    "Status" varchar(16) NOT NULL,
    "Revision" bigint NOT NULL,
    "Attempts" integer NOT NULL,
    "Lease" uuid NULL,
    "LeaseUntilUtcTicks" bigint NULL,
    "CreatedUtcTicks" bigint NOT NULL,
    "UpdatedUtcTicks" bigint NOT NULL,
    "ArtifactLength" bigint NULL,
    "ArtifactSha256" varchar(64) NULL,
    CONSTRAINT "CK_IndependentExportJob_State" CHECK ("Status" IN ('Queued','Running','Succeeded','Failed','Cancelled','Expired') AND "Revision">=1 AND "Attempts" BETWEEN 0 AND 10),
    CONSTRAINT "CK_IndependentExportJob_Lease" CHECK (("Status"='Running' AND "Lease" IS NOT NULL AND "LeaseUntilUtcTicks" IS NOT NULL AND "LeaseUntilUtcTicks">"UpdatedUtcTicks" AND "Attempts">=1) OR ("Status"<>'Running' AND "Lease" IS NULL AND "LeaseUntilUtcTicks" IS NULL)),
    CONSTRAINT "CK_IndependentExportJob_Artifact" CHECK (("Status"='Succeeded' AND "ArtifactLength" IS NOT NULL AND "ArtifactLength">0 AND "ArtifactSha256" IS NOT NULL) OR ("Status"<>'Succeeded' AND "ArtifactLength" IS NULL AND "ArtifactSha256" IS NULL)),
    CONSTRAINT "CK_IndependentExportJob_Clock" CHECK ("CreatedUtcTicks">=0 AND "UpdatedUtcTicks">="CreatedUtcTicks" AND "UpdatedUtcTicks"<=3155378975999999999),
    CONSTRAINT "CK_IndependentExportJob_Format" CHECK ("Format" IN ('csv','xlsx','pdf'))
);
CREATE UNIQUE INDEX IF NOT EXISTS "UX_IndependentExportJob_OwnerKey" ON "IndependentExportJob" ("UserGuid","RoleGuid","OrganizationGuid","IdempotencyKey");
CREATE INDEX IF NOT EXISTS "IX_IndependentExportJob_Queue" ON "IndependentExportJob" ("Status","CreatedUtcTicks","GUID");
CREATE INDEX IF NOT EXISTS "IX_IndependentExportJob_Lease" ON "IndependentExportJob" ("Status","LeaseUntilUtcTicks");
CREATE INDEX IF NOT EXISTS "IX_IndependentExportJob_Retention" ON "IndependentExportJob" ("Status","UpdatedUtcTicks");
CREATE INDEX IF NOT EXISTS "IX_IndependentExportJob_OwnerReportHistory" ON "IndependentExportJob" ("UserGuid","RoleGuid","OrganizationGuid","ReportGuid","CreatedUtcTicks","GUID");
COMMIT;
