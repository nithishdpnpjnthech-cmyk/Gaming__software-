using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261208100000_AuthRefreshAndBranchScope")]
public sealed class AuthRefreshAndBranchScope : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        PostgreSqlMigrationSql.ApplyStage(migrationBuilder, ActiveProvider, "16_auth_refresh_and_branch_scope.sql", "staff_refresh_tokens", """
            (SELECT count(*) FROM information_schema.columns
             WHERE table_schema = current_schema()
               AND table_name = 'users'
               AND is_nullable = 'NO'
               AND column_name IN ('branch_id', 'token_version')) = 2
            AND (SELECT count(*) FROM pg_indexes
                 WHERE schemaname = current_schema()
                   AND indexname IN ('idx_users_branch', 'idx_staff_refresh_tokens_user', 'idx_staff_refresh_tokens_family')) = 3
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Use the reviewed authentication and branch rollback runbook and a verified backup.");
}
