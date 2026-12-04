-- Forward-only expansion; existing rows and the older Agent statuses remain valid.
ALTER TABLE device_commands DROP CONSTRAINT device_commands_command_status_check;
ALTER TABLE device_commands ADD CONSTRAINT device_commands_command_status_check
    CHECK (command_status IN ('PENDING','DISPATCHED','ACKNOWLEDGED','SCHEDULED',
        'SUCCEEDED','FAILED','EXPIRED','REJECTED','UNSUPPORTED','UNKNOWN','CANCELLED'));

ALTER TABLE device_command_logs DROP CONSTRAINT device_command_logs_event_type_check;
ALTER TABLE device_command_logs ADD CONSTRAINT device_command_logs_event_type_check
    CHECK (event_type IN ('CREATED','DISPATCHED','ACKNOWLEDGED','EXECUTING','SCHEDULED',
        'SUCCEEDED','FAILED','EXPIRED','REJECTED','UNSUPPORTED','UNKNOWN','CANCELLED'));
