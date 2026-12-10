START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261209110000_GameCatalogArtwork') THEN
        ALTER TABLE games ADD COLUMN IF NOT EXISTS artwork_data_uri varchar(1400000);
        INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('20261209110000_GameCatalogArtwork', '10.0.0');
    END IF;
END $EF$;

COMMIT;
