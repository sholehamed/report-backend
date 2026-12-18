-- PostgreSQL METADATA store only. Source query verifier continues to use SQL Server.
-- Back up/test a restored copy before applying. No credentials or grants generated.
BEGIN;
DO $$
BEGIN
    IF to_regclass('public."SqlDatabase"') IS NULL OR to_regclass('public."Report"') IS NULL THEN
        RAISE EXCEPTION 'Report metadata database required.';
    END IF;
END $$;
CREATE TABLE IF NOT EXISTS public."CatalogQueryConnection" (
    "CatalogGuid" uuid NOT NULL PRIMARY KEY REFERENCES public."SqlDatabase"("GUID"),
    "DatabaseName" varchar(256) NOT NULL,
    "Server" varchar(253) NOT NULL,
    "Port" integer NOT NULL CHECK ("Port" BETWEEN 1 AND 65535),
    "Username" varchar(128) NOT NULL,
    "ProtectedPassword" varchar(2048) NOT NULL,
    "TrustServerCertificate" boolean NOT NULL,
    "Version" uuid NOT NULL,
    "UpdatedBy" uuid NOT NULL,
    "UpdatedUtc" timestamp without time zone NOT NULL
);
COMMIT;
