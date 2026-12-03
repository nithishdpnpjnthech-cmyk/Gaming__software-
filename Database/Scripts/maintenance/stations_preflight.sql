-- Run on a restored copy after Stage 1, before Stage 2. No data or schema writes.
BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;

SELECT * FROM (VALUES
    ('branches', (SELECT count(*) FROM branches)),
    ('devices', (SELECT count(*) FROM devices)),
    ('customers', (SELECT count(*) FROM customers)),
    ('gaming_sessions', (SELECT count(*) FROM gaming_sessions)),
    ('session_rates', (SELECT count(*) FROM session_rates)),
    ('session_packages', (SELECT count(*) FROM session_packages)),
    ('session_invoices', (SELECT count(*) FROM session_invoices)),
    ('session_payments', (SELECT count(*) FROM session_payments))
) AS counts(table_name, row_count);

SELECT count(*) FILTER (WHERE branch_id IS NOT NULL) AS devices_with_branch,
       count(*) FILTER (WHERE branch_id IS NULL) AS devices_without_branch
FROM devices;

SELECT 'invoices' AS source, currency, count(*) AS rows, sum(total_amount) AS total
FROM session_invoices GROUP BY currency
UNION ALL
SELECT 'payments', currency, count(*), sum(amount)
FROM session_payments GROUP BY currency
ORDER BY source, currency;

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
), unmapped AS (
    SELECT s.id AS session_id, s.device_id, s.branch_id, s.session_status,
           CASE WHEN n.device_id IS NULL THEN 'No eligible device/station candidate'
                ELSE 'Session branch differs from device branch' END AS reason
    FROM gaming_sessions AS s
    LEFT JOIN named AS n ON n.device_id = s.device_id
    WHERE n.device_id IS NULL OR n.branch_id IS DISTINCT FROM s.branch_id
)
SELECT jsonb_pretty(jsonb_build_object(
    'devices_with_and_without_branch', (
        SELECT coalesce(jsonb_agg(jsonb_build_object('device_id', device_id, 'device_code', device_code,
            'branch_id', branch_id) ORDER BY device_code, device_id), '[]') FROM device_inventory),
    'devices_getting_station', (
        SELECT coalesce(jsonb_agg(jsonb_build_object('device_id', device_id, 'device_code', device_code,
            'station_code', station_code, 'station_type', 'PC_STANDARD', 'needs_type_review', true,
            'linked', registration_status = 'APPROVED', 'reason',
            CASE WHEN registration_status = 'APPROVED' THEN 'Approved' ELSE 'Historical sessions only' END)
            ORDER BY device_code, device_id), '[]') FROM named),
    'devices_without_station', (
        SELECT coalesce(jsonb_agg(jsonb_build_object('device_id', device_id, 'device_code', device_code,
            'registration_status', registration_status, 'reason',
            CASE WHEN branch_id IS NULL THEN 'No branch assigned' ELSE 'Not approved and no session history' END)
            ORDER BY device_code, device_id), '[]') FROM device_inventory
        WHERE branch_id IS NULL OR (registration_status <> 'APPROVED' AND NOT has_history)),
    'normalized_code_collisions', (
        SELECT coalesce(jsonb_agg(jsonb_build_object('branch_id', branch_id, 'normalized_code', normalized_code,
            'source_device_code', device_code, 'resolved_code', station_code) ORDER BY branch_id, normalized_code, device_id), '[]')
        FROM named WHERE code_count > 1),
    'mapped_sessions', (SELECT count(*) FROM gaming_sessions) - (SELECT count(*) FROM unmapped),
    'unmapped_sessions_count', (SELECT count(*) FROM unmapped),
    'unmapped_sessions', (SELECT coalesce(jsonb_agg(to_jsonb(unmapped) ORDER BY session_id), '[]') FROM unmapped)
)) AS station_preflight;

COMMIT;
