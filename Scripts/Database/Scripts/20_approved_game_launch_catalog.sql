START TRANSACTION;

DO $EF$
BEGIN
    IF NOT EXISTS(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = '20261209100000_ApprovedGameLaunchCatalog') THEN
        ALTER TABLE game_devices ADD COLUMN IF NOT EXISTS executable_path varchar(1024);
        ALTER TABLE game_devices ADD COLUMN IF NOT EXISTS working_directory varchar(1024);
        ALTER TABLE game_devices ADD COLUMN IF NOT EXISTS launch_arguments_json text;
        ALTER TABLE device_commands ADD COLUMN IF NOT EXISTS payload_json jsonb;
        INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion") VALUES ('20261209100000_ApprovedGameLaunchCatalog', '10.0.0');
    END IF;
END $EF$;

COMMIT;
