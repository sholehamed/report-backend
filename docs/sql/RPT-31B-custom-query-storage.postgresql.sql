-- Run only against the REPORT METADATA database, using the existing EF schema.
-- PostgreSQL variant for the application's legacy timestamp mapping.
BEGIN;
DO $$
BEGIN
    IF to_regclass('"SqlDatabase"') IS NULL OR to_regclass('"Report"') IS NULL THEN
        RAISE EXCEPTION 'Report metadata database required';
    END IF;
END $$;
CREATE TABLE IF NOT EXISTS "CustomQuerySource" (
    "GUID" uuid PRIMARY KEY,
    "Created" timestamp without time zone NOT NULL,
    "CatalogGuid" uuid NOT NULL REFERENCES "SqlDatabase" ("GUID") ON DELETE RESTRICT,
    "OrganizationGuid" uuid NOT NULL,
    "OwnerRoleGuid" uuid NOT NULL,
    "CurrentVersion" integer NOT NULL CHECK ("CurrentVersion" >= 1)
);
CREATE TABLE IF NOT EXISTS "CustomQueryRevision" (
    "GUID" uuid PRIMARY KEY,
    "Created" timestamp without time zone NOT NULL,
    "QueryGuid" uuid NOT NULL REFERENCES "CustomQuerySource" ("GUID") ON DELETE RESTRICT,
    "Version" integer NOT NULL CHECK ("Version" >= 1),
    "AuthorRoleGuid" uuid NOT NULL,
    "DraftJson" text NOT NULL
);
CREATE INDEX IF NOT EXISTS "IX_CustomQuerySource_CatalogGuid" ON "CustomQuerySource" ("CatalogGuid");
CREATE INDEX IF NOT EXISTS "IX_CustomQuerySource_OrganizationGuid_OwnerRoleGuid_CatalogGuid" ON "CustomQuerySource" ("OrganizationGuid","OwnerRoleGuid","CatalogGuid");
CREATE UNIQUE INDEX IF NOT EXISTS "IX_CustomQueryRevision_QueryGuid_Version" ON "CustomQueryRevision" ("QueryGuid","Version");
COMMIT;
