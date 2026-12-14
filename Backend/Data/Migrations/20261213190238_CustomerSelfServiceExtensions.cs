using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GamingCafe.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CustomerSelfServiceExtensions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "customer_extension_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    extension_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_extension_orders", x => x.id);
                    table.ForeignKey(
                        name: "FK_customer_extension_orders_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_customer_extension_orders_gaming_sessions_session_id",
                        column: x => x.session_id,
                        principalTable: "gaming_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_customer_extension_orders_session_extension_requests_extens~",
                        column: x => x.extension_request_id,
                        principalTable: "session_extension_requests",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_customer_extension_orders_customer_id",
                table: "customer_extension_orders",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "IX_customer_extension_orders_session_id",
                table: "customer_extension_orders",
                column: "session_id");

            migrationBuilder.CreateIndex(
                name: "ux_customer_extension_orders_key",
                table: "customer_extension_orders",
                column: "idempotency_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_customer_extension_orders_request",
                table: "customer_extension_orders",
                column: "extension_request_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "customer_extension_orders");
        }
    }
}
