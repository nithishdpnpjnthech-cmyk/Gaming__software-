-- Rollback for Stage 17: Multi-branch isolation columns on business modules.
BEGIN;
DROP INDEX IF EXISTS ux_cash_drawer_shifts_single_open;
CREATE UNIQUE INDEX ux_cash_drawer_shifts_single_open
    ON cash_drawer_shifts(status) WHERE status = 'OPEN';

DROP INDEX IF EXISTS idx_station_bookings_branch;
ALTER TABLE station_bookings DROP COLUMN IF EXISTS branch_id;

DROP INDEX IF EXISTS idx_pos_orders_branch;
ALTER TABLE pos_orders DROP COLUMN IF EXISTS branch_id;

DROP INDEX IF EXISTS idx_pos_products_branch;
ALTER TABLE pos_products DROP COLUMN IF EXISTS branch_id;

DROP INDEX IF EXISTS idx_expenses_branch;
ALTER TABLE expenses DROP COLUMN IF EXISTS branch_id;

DROP INDEX IF EXISTS idx_cash_drawer_shifts_branch;
ALTER TABLE cash_drawer_shifts DROP COLUMN IF EXISTS branch_id;
COMMIT;
