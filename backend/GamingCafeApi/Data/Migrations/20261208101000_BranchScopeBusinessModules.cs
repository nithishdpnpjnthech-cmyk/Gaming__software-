using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261208101000_BranchScopeBusinessModules")]
public sealed class BranchScopeBusinessModules : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            SET LOCAL lock_timeout = '5s';

            ALTER TABLE cash_drawer_shifts
                ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
                    REFERENCES branches(id) ON DELETE RESTRICT;
            CREATE INDEX IF NOT EXISTS idx_cash_drawer_shifts_branch ON cash_drawer_shifts(branch_id);

            DROP INDEX IF EXISTS ux_cash_drawer_shifts_single_open;
            CREATE UNIQUE INDEX ux_cash_drawer_shifts_single_open
                ON cash_drawer_shifts(branch_id, status) WHERE status = 'OPEN';

            ALTER TABLE expenses
                ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
                    REFERENCES branches(id) ON DELETE RESTRICT;
            CREATE INDEX IF NOT EXISTS idx_expenses_branch ON expenses(branch_id);

            ALTER TABLE pos_products
                ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
                    REFERENCES branches(id) ON DELETE RESTRICT;
            CREATE INDEX IF NOT EXISTS idx_pos_products_branch ON pos_products(branch_id);

            ALTER TABLE pos_orders
                ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
                    REFERENCES branches(id) ON DELETE RESTRICT;
            CREATE INDEX IF NOT EXISTS idx_pos_orders_branch ON pos_orders(branch_id);

            ALTER TABLE station_bookings
                ADD COLUMN IF NOT EXISTS branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31'
                    REFERENCES branches(id) ON DELETE RESTRICT;
            CREATE INDEX IF NOT EXISTS idx_station_bookings_branch ON station_bookings(branch_id);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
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
            """);
    }
}
