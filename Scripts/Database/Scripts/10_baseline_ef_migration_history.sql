-- Records the EF Core migrations as applied on a database that was built directly from
-- scripts 01-09 (for example by Setup-GamingCafeDB.ps1). The EF migrations embed exactly
-- these scripts, so the schema is identical, but without this history EF reports them as
-- pending and GET /api/health/ready returns 503.
--
-- Safe to re-run. It refuses to record anything unless the objects the two migrations
-- create are really present, so it can never hide a missing schema change.
BEGIN;

DO $$
DECLARE
    missing TEXT := '';
BEGIN
    IF to_regclass('public.notification_outbox') IS NULL THEN missing := missing || ' table notification_outbox;'; END IF;
    IF to_regclass('public.pricing_quotes') IS NULL THEN missing := missing || ' table pricing_quotes;'; END IF;
    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'devices' AND column_name = 'kiosk_state_updated_at_utc')
        THEN missing := missing || ' column devices.kiosk_state_updated_at_utc;'; END IF;
    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'session_invoices' AND column_name = 'tax_percentage_snapshot')
        THEN missing := missing || ' column session_invoices.tax_percentage_snapshot;'; END IF;
    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'gaming_sessions' AND column_name = 'quote_id')
        THEN missing := missing || ' column gaming_sessions.quote_id;'; END IF;
    IF NOT EXISTS (SELECT 1 FROM information_schema.columns WHERE table_schema = 'public' AND table_name = 'session_rates' AND column_name = 'minimum_charge')
        THEN missing := missing || ' column session_rates.minimum_charge;'; END IF;
    IF missing <> '' THEN
        RAISE EXCEPTION 'Schema is incomplete, migration history NOT recorded. Run scripts 01-09 first. Missing:%', missing;
    END IF;
END $$;

CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
    "MigrationId" character varying(150) NOT NULL,
    "ProductVersion" character varying(32) NOT NULL,
    CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
);

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES
    ('20261202120000_InitialPostgreSqlSchema', '10.0.0'),
    ('20261203120000_PricingSnapshotAndQuotes', '10.0.0')
ON CONFLICT ("MigrationId") DO NOTHING;

COMMIT;

SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId";
