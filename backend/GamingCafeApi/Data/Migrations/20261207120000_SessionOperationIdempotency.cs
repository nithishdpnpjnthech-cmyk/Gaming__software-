using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261207120000_SessionOperationIdempotency")]
public sealed class SessionOperationIdempotency : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "session_operations",
            columns: table => new
            {
                caller_id = table.Column<Guid>(type: "uuid", nullable: false),
                operation = table.Column<string>(type: "character varying(16)", nullable: false),
                idempotency_key = table.Column<string>(type: "character varying(128)", nullable: false),
                request_fingerprint = table.Column<string>(type: "character varying(64)", nullable: false),
                status_code = table.Column<int>(type: "integer", nullable: false),
                response_body = table.Column<string>(type: "text", nullable: false),
                created_at_utc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
            },
            constraints: table => table.PrimaryKey("pk_session_operations",
                row => new { row.caller_id, row.operation, row.idempotency_key }));
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropTable("session_operations");
}
