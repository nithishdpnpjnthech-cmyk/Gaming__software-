BEGIN;
SET LOCAL lock_timeout = '5s';
LOCK TABLE devices, gaming_sessions IN SHARE ROW EXCLUSIVE MODE;

ALTER TABLE devices ADD CONSTRAINT uq_devices_id_branch UNIQUE (id, branch_id);

CREATE TABLE stations (
    id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
    branch_id uuid NOT NULL REFERENCES branches(id) ON DELETE RESTRICT,
    code varchar(83) NOT NULL CHECK (code ~ '^[A-Z0-9-]+(~[0-9a-f]{32})?$'),
    display_name varchar(100) NOT NULL CHECK (btrim(display_name) <> ''),
    station_type varchar(32) NOT NULL CHECK (station_type IN ('PC_STANDARD', 'PC_HIGH_END', 'PS5', 'XBOX', 'VIP')),
    needs_type_review boolean NOT NULL DEFAULT true,
    is_active boolean NOT NULL DEFAULT true,
    device_id uuid,
    created_at timestamptz NOT NULL DEFAULT now(),
    updated_at timestamptz NOT NULL DEFAULT now(),
    CONSTRAINT uq_stations_branch_code UNIQUE (branch_id, code),
    CONSTRAINT uq_stations_id_branch UNIQUE (id, branch_id),
    CONSTRAINT fk_stations_device_branch FOREIGN KEY (device_id, branch_id)
        REFERENCES devices(id, branch_id) ON DELETE RESTRICT
);
CREATE UNIQUE INDEX uq_stations_device ON stations(device_id) WHERE device_id IS NOT NULL;

-- Keep this projection in sync with maintenance/stations_preflight.sql.
WITH device_inventory AS (
    SELECT d.id AS device_id, d.device_code, d.branch_id, d.registration_status,
           btrim(regexp_replace(upper(btrim(d.device_code)), '[^A-Z0-9]+', '-', 'g'), '-') AS normalized_code,
           EXISTS (SELECT 1 FROM gaming_sessions AS s WHERE s.device_id = d.id) AS has_history
    FROM devices AS d
), candidates AS (
    SELECT *, count(*) OVER (PARTITION BY branch_id, normalized_code) AS code_count
    FROM device_inventory
    WHERE branch_id IS NOT NULL AND (registration_status = 'APPROVED' OR has_history)
), named AS (
    SELECT *, CASE
        WHEN normalized_code = '' OR code_count > 1
        THEN coalesce(nullif(normalized_code, ''), 'STATION') || '~' || replace(device_id::text, '-', '')
        ELSE normalized_code
    END AS station_code
    FROM candidates
)
INSERT INTO stations (id, branch_id, code, display_name, station_type, needs_type_review, is_active, device_id)
SELECT n.device_id, n.branch_id, n.station_code, coalesce(nullif(btrim(d.display_name), ''), n.station_code),
       'PC_STANDARD', true, n.registration_status = 'APPROVED',
       CASE WHEN n.registration_status = 'APPROVED' THEN n.device_id END
FROM named AS n JOIN devices AS d ON d.id = n.device_id;

ALTER TABLE gaming_sessions ADD COLUMN station_id uuid;
UPDATE gaming_sessions AS s SET station_id = t.id
FROM stations AS t WHERE t.id = s.device_id AND t.branch_id = s.branch_id;

DO $$
BEGIN
    IF EXISTS (SELECT 1 FROM gaming_sessions WHERE station_id IS NULL) THEN
        RAISE EXCEPTION 'Unmapped sessions: run the Stage 2 stations preflight';
    END IF;
END;
$$;

ALTER TABLE gaming_sessions
    ALTER COLUMN station_id SET NOT NULL,
    ADD CONSTRAINT fk_gaming_sessions_station_branch FOREIGN KEY (station_id, branch_id)
        REFERENCES stations(id, branch_id) ON DELETE RESTRICT;
CREATE INDEX idx_gaming_sessions_station ON gaming_sessions(station_id);
CREATE UNIQUE INDEX uq_single_active_session_per_station
    ON gaming_sessions(station_id) WHERE session_status IN ('ACTIVE', 'PAUSED');

-- Serialize link changes and session creation, including legacy device-only inserts.
CREATE FUNCTION gcms_guard_station_link() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    prior_device uuid;
    is_revocation boolean;
BEGIN
    PERFORM pg_advisory_xact_lock(73025, 2);
    IF TG_OP = 'UPDATE' THEN prior_device := OLD.device_id; END IF;
    IF TG_OP = 'UPDATE' AND NEW.device_id IS NOT DISTINCT FROM prior_device THEN RETURN NEW; END IF;

    IF NEW.device_id IS NOT NULL AND NOT EXISTS (
        SELECT 1 FROM devices WHERE id = NEW.device_id AND registration_status = 'APPROVED'
    ) THEN
        RAISE EXCEPTION 'Only an approved device can be assigned to a station'
            USING ERRCODE = '23514', CONSTRAINT = 'ck_stations_approved_device';
    END IF;
    is_revocation := NEW.device_id IS NULL AND EXISTS (
        SELECT 1 FROM devices WHERE id = prior_device AND registration_status <> 'APPROVED'
    );
    IF NOT is_revocation AND EXISTS (
        SELECT 1 FROM gaming_sessions
        WHERE session_status IN ('ACTIVE', 'PAUSED')
          AND (station_id = NEW.id OR device_id = prior_device OR device_id = NEW.device_id)
    ) THEN
        RAISE EXCEPTION 'End active or paused sessions before changing the station assignment'
            USING ERRCODE = '23514', CONSTRAINT = 'ck_stations_assignment_idle';
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_stations_guard_link
    BEFORE INSERT OR UPDATE OF device_id ON stations FOR EACH ROW EXECUTE FUNCTION gcms_guard_station_link();

CREATE FUNCTION gcms_sync_station_device_approval() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    normalized_code text;
BEGIN
    IF TG_OP = 'UPDATE' THEN
        IF OLD.registration_status = NEW.registration_status THEN RETURN NEW; END IF;
        IF OLD.registration_status = 'APPROVED' THEN
            UPDATE stations SET device_id = NULL, updated_at = now() WHERE device_id = NEW.id;
        END IF;
    END IF;

    IF NEW.registration_status = 'APPROVED' THEN
        PERFORM pg_advisory_xact_lock(73025, 2);
        -- Existing stations, including explicitly unlinked ones, keep their operator-managed assignment.
        IF NOT EXISTS (SELECT 1 FROM stations WHERE id = NEW.id OR device_id = NEW.id) THEN
            normalized_code := btrim(regexp_replace(upper(btrim(NEW.device_code)), '[^A-Z0-9]+', '-', 'g'), '-');
            IF normalized_code = '' OR EXISTS (
                SELECT 1 FROM stations WHERE branch_id = NEW.branch_id AND code = normalized_code
            ) THEN
                normalized_code := coalesce(nullif(normalized_code, ''), 'STATION') || '~' || replace(NEW.id::text, '-', '');
            END IF;
            INSERT INTO stations (id, branch_id, code, display_name, station_type, device_id)
            VALUES (NEW.id, NEW.branch_id, normalized_code, coalesce(nullif(btrim(NEW.display_name), ''), normalized_code),
                    'PC_STANDARD', NEW.id);
        END IF;
    END IF;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_devices_sync_station
    AFTER INSERT OR UPDATE OF registration_status ON devices FOR EACH ROW
    EXECUTE FUNCTION gcms_sync_station_device_approval();

CREATE FUNCTION gcms_resolve_session_station() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE
    linked_station uuid;
BEGIN
    PERFORM pg_advisory_xact_lock(73025, 2);
    SELECT t.id INTO linked_station
    FROM stations AS t JOIN devices AS d ON d.id = t.device_id
    WHERE t.device_id = NEW.device_id AND t.branch_id = NEW.branch_id AND t.is_active
      AND d.registration_status = 'APPROVED';
    IF linked_station IS NULL OR (NEW.station_id IS NOT NULL AND NEW.station_id <> linked_station) THEN
        RAISE EXCEPTION 'Select an active station with the approved device assigned'
            USING ERRCODE = '23514', CONSTRAINT = 'ck_gaming_sessions_current_station';
    END IF;
    NEW.station_id := linked_station;
    RETURN NEW;
END;
$$;
CREATE TRIGGER trg_gaming_sessions_resolve_station
    BEFORE INSERT ON gaming_sessions FOR EACH ROW EXECUTE FUNCTION gcms_resolve_session_station();

COMMIT;
