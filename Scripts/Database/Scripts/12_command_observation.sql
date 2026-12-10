-- Forward-only command result storage.  Existing command history remains intact.
ALTER TABLE device_commands
    ADD COLUMN IF NOT EXISTS result_payload jsonb;
