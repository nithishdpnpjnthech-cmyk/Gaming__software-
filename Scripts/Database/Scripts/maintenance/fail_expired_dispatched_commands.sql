-- Run in an explicit transaction. Review returned rows before committing.
WITH expired_dispatches AS (
    UPDATE device_commands
    SET command_status = 'FAILED',
        completed_at = CURRENT_TIMESTAMP,
        error_message = 'Dispatch expired without acknowledgement'
    WHERE command_status = 'DISPATCHED'
      AND completed_at IS NULL
      AND expires_at <= CURRENT_TIMESTAMP
    RETURNING id, device_id, command_type, expires_at, completed_at, error_message
), logged AS (
    INSERT INTO device_command_logs (command_id, event_type, details, event_time)
    SELECT id, 'FAILED', error_message, completed_at
    FROM expired_dispatches
    RETURNING command_id
)
SELECT dispatch.id, dispatch.device_id, dispatch.command_type,
       dispatch.expires_at, dispatch.completed_at, dispatch.error_message
FROM expired_dispatches AS dispatch
JOIN logged ON logged.command_id = dispatch.id
ORDER BY dispatch.expires_at, dispatch.id;
