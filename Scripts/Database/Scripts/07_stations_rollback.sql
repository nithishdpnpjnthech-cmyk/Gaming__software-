BEGIN;
SET LOCAL lock_timeout = '5s';
LOCK TABLE devices, gaming_sessions, stations IN SHARE ROW EXCLUSIVE MODE;

-- Protect station-only state before removing the Stage 2 schema.
DO $$
BEGIN
    IF EXISTS (
        SELECT 1 FROM stations AS t LEFT JOIN devices AS d ON d.id = t.id
        WHERE d.id IS NULL OR t.station_type <> 'PC_STANDARD' OR NOT t.needs_type_review
           OR (t.device_id IS NOT NULL AND t.device_id <> t.id)
           OR t.updated_at <> t.created_at
    ) OR EXISTS (SELECT 1 FROM gaming_sessions WHERE station_id <> device_id) THEN
        RAISE EXCEPTION 'Stage 2 rollback would discard station changes or non-original session assignments';
    END IF;
END;
$$;

DROP TRIGGER trg_gaming_sessions_resolve_station ON gaming_sessions;
DROP TRIGGER trg_devices_sync_station ON devices;
DROP TRIGGER trg_stations_guard_link ON stations;
DROP FUNCTION gcms_resolve_session_station();
DROP FUNCTION gcms_sync_station_device_approval();
DROP FUNCTION gcms_guard_station_link();
ALTER TABLE gaming_sessions DROP COLUMN station_id;
DROP TABLE stations;
ALTER TABLE devices DROP CONSTRAINT uq_devices_id_branch;
COMMIT;
