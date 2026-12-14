-- Non-destructive patch to allow UNLOCK and session lifecycle command types in device_commands
-- Preserves 01_schema.sql untouched while aligning DB constraint with SystemConstants.CommandTypes.
BEGIN;

ALTER TABLE device_commands DROP CONSTRAINT IF EXISTS device_commands_command_type_check;
ALTER TABLE device_commands ADD CONSTRAINT device_commands_command_type_check
    CHECK (command_type IN (
        'WAKE', 'SHUTDOWN', 'RESTART', 'SLEEP', 'HIBERNATE',
        'LOCK', 'UNLOCK', 'GET_STATUS',
        'START_SESSION', 'PAUSE_SESSION', 'RESUME_SESSION', 'END_SESSION', 'UPDATE_SESSION_TIMER'
    ));

COMMIT;
