START TRANSACTION;

DO $EF$
BEGIN
    IF EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261209100000_ApprovedGameLaunchCatalog') THEN
        ALTER TABLE device_commands DROP COLUMN IF EXISTS payload_json;
        ALTER TABLE game_devices DROP COLUMN IF EXISTS launch_arguments_json;
        ALTER TABLE game_devices DROP COLUMN IF EXISTS working_directory;
        ALTER TABLE game_devices DROP COLUMN IF EXISTS executable_path;
        DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261209100000_ApprovedGameLaunchCatalog';
    END IF;
END $EF$;

COMMIT;
