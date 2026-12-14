using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261203120000_BranchFoundation")]
public sealed class BranchFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        PostgreSqlMigrationSql.ApplyStage(migrationBuilder, ActiveProvider, "06_branch_foundation.sql", "branches", """
            (SELECT count(*) FROM information_schema.columns
             WHERE table_schema = current_schema() AND column_name = 'branch_id' AND is_nullable = 'NO'
               AND table_name IN ('devices','customers','gaming_sessions','session_rates','session_packages')) = 5
            AND EXISTS (SELECT 1 FROM branches WHERE id = '8d96b9bb-59c0-4ec9-8516-8fd899b79f31')
            AND (SELECT count(*) FROM pg_indexes WHERE schemaname = current_schema()
                 AND indexname IN ('idx_devices_branch','idx_customers_branch','idx_gaming_sessions_branch',
                                   'idx_session_rates_branch','idx_session_packages_branch')) = 5
            AND NOT EXISTS (
                SELECT 1 FROM unnest(ARRAY['devices','customers','gaming_sessions','session_rates','session_packages']) AS t(name)
                WHERE NOT EXISTS (
                    SELECT 1 FROM pg_constraint
                    WHERE contype = 'f' AND convalidated AND confrelid = 'branches'::regclass
                      AND conrelid = to_regclass(format('%I.%I', current_schema(), t.name))
                      AND conkey = ARRAY[(SELECT attnum FROM pg_attribute
                                          WHERE attrelid = conrelid AND attname = 'branch_id')]
                )
            )
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Use the reviewed branch rollback runbook and a verified backup.");
}
