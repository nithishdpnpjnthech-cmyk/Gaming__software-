using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261210120000_BranchEntitlements")]
public sealed class BranchEntitlements : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE user_branch_assignments (
                user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                branch_id uuid NOT NULL REFERENCES branches(id) ON DELETE CASCADE,
                PRIMARY KEY (user_id, branch_id)
            );
            CREATE INDEX idx_user_branch_assignments_branch ON user_branch_assignments(branch_id);
            ALTER TABLE audit_logs ADD COLUMN branch_ids uuid[] NOT NULL DEFAULT '{}';
            ALTER TABLE security_events ADD COLUMN branch_ids uuid[] NOT NULL DEFAULT '{}';
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("Removing this migration would discard recorded branch entitlements and audit attribution.");
}
