-- The row lock taken by each upsert serializes changes for a device until
-- commit, unlike a sequence whose values can commit out of order.
CREATE TABLE device_session_revisions (
    device_id uuid PRIMARY KEY REFERENCES devices(id) ON DELETE CASCADE,
    revision bigint NOT NULL DEFAULT 0 CHECK (revision >= 0)
);
INSERT INTO device_session_revisions (device_id, revision)
SELECT id, 0 FROM devices;

CREATE OR REPLACE FUNCTION gcms_bump_device_session_revision() RETURNS trigger
LANGUAGE plpgsql AS $$
DECLARE target uuid;
BEGIN
    IF TG_OP = 'UPDATE' AND NEW.session_revision = OLD.session_revision THEN
        RETURN NEW;
    END IF;
    -- Always acquire both transfer rows in the same order to avoid deadlocks.
    FOR target IN
        SELECT DISTINCT id FROM unnest(CASE WHEN TG_OP = 'INSERT' THEN ARRAY[NEW.device_id]
            ELSE ARRAY[OLD.device_id, NEW.device_id] END) AS u(id) ORDER BY id
    LOOP
        INSERT INTO device_session_revisions (device_id, revision) VALUES (target, 1)
        ON CONFLICT (device_id) DO UPDATE SET revision = device_session_revisions.revision + 1;
    END LOOP;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_gcms_device_session_revision AFTER INSERT OR UPDATE ON gaming_sessions
FOR EACH ROW EXECUTE FUNCTION gcms_bump_device_session_revision();
