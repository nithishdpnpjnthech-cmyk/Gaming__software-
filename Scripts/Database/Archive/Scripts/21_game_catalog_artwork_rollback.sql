START TRANSACTION;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261209110000_GameCatalogArtwork') THEN
        IF EXISTS(SELECT 1 FROM games WHERE artwork_data_uri IS NOT NULL) THEN
            RAISE EXCEPTION 'Cannot roll back game artwork migration while artwork exists.';
        END IF;
        ALTER TABLE games DROP COLUMN IF EXISTS artwork_data_uri;
        DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261209110000_GameCatalogArtwork';
    END IF;
END $EF$;

COMMIT;
