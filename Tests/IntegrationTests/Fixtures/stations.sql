INSERT INTO devices (id, device_code, display_name, registration_status) VALUES
    ('10000000-0000-0000-0000-000000000004', 'PC STANDARD 01', 'Collision PC', 'APPROVED'),
    ('10000000-0000-0000-0000-000000000005', 'PC-LEGACY-05', 'Idle approved PC', 'APPROVED'),
    ('10000000-0000-0000-0000-000000000006', 'PC-REJECTED-06', 'Rejected with history', 'REJECTED'),
    ('10000000-0000-0000-0000-000000000007', 'PC-REJECTED-07', 'Rejected without history', 'REJECTED');

INSERT INTO gaming_sessions (
    id, device_id, customer_name, session_status,
    applied_rate_name, applied_hourly_rate, allocated_duration_minutes,
    start_time_utc, end_time_utc, actual_end_time_utc, base_amount, tax_amount, total_amount
) VALUES
    ('30000000-0000-0000-0000-000000000004', '10000000-0000-0000-0000-000000000004',
     'Paused Guest', 'PAUSED', 'Standard', 60.00, 60, '2026-01-01T10:00Z', '2026-01-01T11:00Z', NULL, 60.00, 9.15, 60.00),
    ('30000000-0000-0000-0000-000000000006', '10000000-0000-0000-0000-000000000006',
     'Historic Guest', 'COMPLETED', 'Standard', 60.00, 60, '2026-01-01T10:00Z', '2026-01-01T11:00Z', '2026-01-01T11:00Z', 60.00, 9.15, 60.00);
