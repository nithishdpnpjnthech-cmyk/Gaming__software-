-- Revision is maintained in the same transaction as session state. It is a
-- per-session value and does not order different sessions or event delivery.
ALTER TABLE gaming_sessions ADD COLUMN IF NOT EXISTS session_revision bigint NOT NULL DEFAULT 1;

CREATE OR REPLACE FUNCTION gcms_increment_session_revision() RETURNS trigger
LANGUAGE plpgsql AS $$
BEGIN
    IF (NEW.device_id, NEW.session_status, NEW.allocated_duration_minutes,
        NEW.start_time_utc, NEW.end_time_utc, NEW.actual_end_time_utc, NEW.paused_at_utc)
       IS DISTINCT FROM
       (OLD.device_id, OLD.session_status, OLD.allocated_duration_minutes,
        OLD.start_time_utc, OLD.end_time_utc, OLD.actual_end_time_utc, OLD.paused_at_utc) THEN
        NEW.session_revision := OLD.session_revision + 1;
    ELSE
        NEW.session_revision := OLD.session_revision;
    END IF;
    RETURN NEW;
END;
$$;

CREATE TRIGGER trg_gcms_session_revision BEFORE UPDATE ON gaming_sessions
FOR EACH ROW EXECUTE FUNCTION gcms_increment_session_revision();
