using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GamingCafe.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class SessionActivationRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "session_activations",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    invoice_id = table.Column<Guid>(type: "uuid", nullable: false),
                    amount = table.Column<decimal>(type: "numeric(10,2)", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    unlock_command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    detail = table.Column<string>(type: "character varying(400)", maxLength: 400, nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    deadline_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    resolved_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_session_activations", x => x.id);
                    table.CheckConstraint("ck_session_activations_status", "status IN ('PENDING_UNLOCK','ACTIVE','REFUNDED','REVIEW','SUPERSEDED')");
                    table.ForeignKey(
                        name: "FK_session_activations_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_session_activations_device_commands_unlock_command_id",
                        column: x => x.unlock_command_id,
                        principalTable: "device_commands",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_session_activations_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_session_activations_gaming_sessions_session_id",
                        column: x => x.session_id,
                        principalTable: "gaming_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_session_activations_session_invoices_invoice_id",
                        column: x => x.invoice_id,
                        principalTable: "session_invoices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_session_activations_customer_id",
                table: "session_activations",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "IX_session_activations_device_id",
                table: "session_activations",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "IX_session_activations_invoice_id",
                table: "session_activations",
                column: "invoice_id");

            migrationBuilder.CreateIndex(
                name: "ix_session_activations_status",
                table: "session_activations",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "IX_session_activations_unlock_command_id",
                table: "session_activations",
                column: "unlock_command_id");

            migrationBuilder.CreateIndex(
                name: "ux_session_activations_session",
                table: "session_activations",
                column: "session_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "session_activations");
        }
    }
}
