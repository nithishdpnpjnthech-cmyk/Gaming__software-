-- Preserve all existing event types while allowing the transfer event emitted
-- by ArenaActionsService. Applied transactionally by the EF migration.
ALTER TABLE session_events DROP CONSTRAINT session_events_event_type_check;
ALTER TABLE session_events ADD CONSTRAINT session_events_event_type_check CHECK (event_type IN (
    'SESSION_CREATED', 'SESSION_PAID', 'SESSION_STARTED', 'SESSION_PAUSED', 'SESSION_RESUMED',
    'EXTENSION_REQUESTED', 'EXTENSION_APPROVED', 'EXTENSION_REJECTED',
    'WARNING_15MIN_ISSUED', 'WARNING_5MIN_ISSUED', 'SESSION_EXPIRED', 'SESSION_TERMINATED',
    'SESSION_CANCELLED', 'CLIENT_DISCONNECTED', 'CLIENT_RECONNECTED', 'STATION_LOCKED',
    'STATION_UNLOCKED', 'SESSION_TRANSFERRED'
));
