INSERT INTO devices (id, device_code, display_name, registration_status) VALUES
    ('10000000-0000-0000-0000-000000000001', 'PC-STANDARD-01', 'Standard PC', 'APPROVED'),
    ('10000000-0000-0000-0000-000000000002', 'PC-RETIRED-02', 'Retired PC', 'REVOKED'),
    ('10000000-0000-0000-0000-000000000003', 'PC-PENDING-03', 'Pending PC', 'PENDING');

INSERT INTO customers (id, customer_code, name) VALUES
    ('20000000-0000-0000-0000-000000000001', 'MEMBER-01', 'Fixture Member');

INSERT INTO gaming_sessions (
    id, device_id, customer_id, customer_name, session_status,
    applied_rate_name, applied_hourly_rate, allocated_duration_minutes,
    start_time_utc, end_time_utc, actual_end_time_utc, base_amount, tax_amount, total_amount, payment_status
) VALUES
    ('30000000-0000-0000-0000-000000000001', '10000000-0000-0000-0000-000000000001',
     '20000000-0000-0000-0000-000000000001', 'Fixture Member', 'ACTIVE',
     'Standard', 60.00, 60, '2026-01-01T10:00Z', '2026-01-01T11:00Z', NULL, 60.00, 9.15, 60.00, 'PAID'),
    ('30000000-0000-0000-0000-000000000002', '10000000-0000-0000-0000-000000000002',
     NULL, 'Fixture Guest', 'COMPLETED',
     'Historic', 120.00, 60, '2026-01-01T10:00Z', '2026-01-01T11:00Z', '2026-01-01T11:00Z', 120.00, 18.31, 120.00, 'PAID');

INSERT INTO session_invoices (id, session_id, invoice_number, subtotal, tax_amount, total_amount, invoice_status)
SELECT s.id, s.id, 'FIXTURE-' || s.id, s.base_amount, s.tax_amount, s.total_amount, 'PAID'
FROM gaming_sessions AS s;

INSERT INTO session_payments (invoice_id, session_id, amount, idempotency_key)
SELECT i.id, i.session_id, i.total_amount, 'FIXTURE-' || i.id
FROM session_invoices AS i;
