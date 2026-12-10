-- Read-only preflight for Stage 1 and for the prospective Stage 2 station backfill.
SELECT
    (SELECT count(*) FROM devices) AS devices,
    (SELECT count(*) FROM customers) AS customers,
    (SELECT count(*) FROM gaming_sessions) AS sessions,
    (SELECT count(*) FROM session_rates) AS rates,
    (SELECT count(*) FROM session_packages) AS packages,
    (SELECT count(*) FROM session_invoices) AS invoices,
    (SELECT count(*) FROM session_payments) AS payments,
    (SELECT coalesce(sum(total_amount), 0) FROM gaming_sessions) AS session_total,
    (SELECT coalesce(sum(total_amount), 0) FROM session_invoices) AS invoice_total,
    (SELECT coalesce(sum(amount), 0) FROM session_payments) AS payment_total;

CREATE TEMP VIEW branch_stage1_station_candidates AS
SELECT d.id AS device_id,
       d.device_code,
       left(upper(btrim(d.device_code)), 32) AS prospective_code
FROM devices AS d
WHERE d.registration_status = 'APPROVED'
   OR EXISTS (SELECT 1 FROM gaming_sessions AS s WHERE s.device_id = d.id);

SELECT count(*) AS station_candidates FROM branch_stage1_station_candidates;

SELECT s.id AS session_id, s.device_id, c.device_code, c.prospective_code
FROM gaming_sessions AS s
LEFT JOIN branch_stage1_station_candidates AS c ON c.device_id = s.device_id
ORDER BY s.id;

SELECT count(*) FILTER (WHERE c.device_id IS NOT NULL) AS mapped_sessions,
       count(*) FILTER (WHERE c.device_id IS NULL) AS unmapped_sessions
FROM gaming_sessions AS s
LEFT JOIN branch_stage1_station_candidates AS c ON c.device_id = s.device_id;

SELECT prospective_code, count(*) AS devices, string_agg(device_code, ', ' ORDER BY device_code) AS source_codes
FROM branch_stage1_station_candidates
GROUP BY prospective_code
HAVING count(*) > 1
ORDER BY prospective_code;

SELECT count(*) FILTER (WHERE prospective_code = '') AS blank_candidates,
       count(*) FILTER (WHERE length(btrim(device_code)) > 32) AS source_codes_over_32_chars
FROM branch_stage1_station_candidates;

DROP VIEW branch_stage1_station_candidates;
