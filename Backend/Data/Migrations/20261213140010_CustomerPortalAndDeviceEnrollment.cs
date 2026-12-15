using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GamingCafe.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class CustomerPortalAndDeviceEnrollment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "customer_accounts",
                columns: table => new
                {
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    username = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    username_normalized = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    mobile_e164 = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    password_hash = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    mobile_verified_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    terms_version = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    terms_accepted_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    failed_login_count = table.Column<int>(type: "integer", nullable: false),
                    locked_until_utc = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    password_changed_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_accounts", x => x.customer_id);
                    table.ForeignKey(
                        name: "FK_customer_accounts_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "customer_otp_challenges",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    purpose = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mobile_e164 = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: true),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    registration_payload = table.Column<string>(type: "jsonb", nullable: true),
                    attempts = table.Column<int>(type: "integer", nullable: false),
                    max_attempts = table.Column<int>(type: "integer", nullable: false),
                    send_count = table.Column<int>(type: "integer", nullable: false),
                    is_decoy = table.Column<bool>(type: "boolean", nullable: false),
                    last_sent_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    consumed_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_otp_challenges", x => x.id);
                    table.CheckConstraint("ck_customer_otp_purpose", "purpose IN ('REGISTER','LOGIN','RECOVERY')");
                    table.ForeignKey(
                        name: "FK_customer_otp_challenges_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_customer_otp_challenges_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "customer_portal_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    token_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    revoked_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    last_used_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_customer_portal_sessions", x => x.id);
                    table.ForeignKey(
                        name: "FK_customer_portal_sessions_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_customer_portal_sessions_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "device_enrollment_codes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    code_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    station_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    expires_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    max_uses = table.Column<int>(type: "integer", nullable: false),
                    use_count = table.Column<int>(type: "integer", nullable: false),
                    revoked_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    revoked_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    last_used_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: true),
                    last_used_device_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_device_enrollment_codes", x => x.id);
                    table.CheckConstraint("ck_device_enrollment_uses", "max_uses BETWEEN 1 AND 50 AND use_count BETWEEN 0 AND max_uses");
                    table.ForeignKey(
                        name: "FK_device_enrollment_codes_devices_last_used_device_id",
                        column: x => x.last_used_device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_device_enrollment_codes_users_created_by_user_id",
                        column: x => x.created_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_device_enrollment_codes_users_revoked_by_user_id",
                        column: x => x.revoked_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ux_customer_accounts_mobile",
                table: "customer_accounts",
                column: "mobile_e164",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_customer_accounts_username",
                table: "customer_accounts",
                column: "username_normalized",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_customer_otp_challenges_customer_id",
                table: "customer_otp_challenges",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_otp_device_created",
                table: "customer_otp_challenges",
                columns: new[] { "device_id", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "ix_customer_otp_mobile_created",
                table: "customer_otp_challenges",
                columns: new[] { "mobile_e164", "created_at_utc" });

            migrationBuilder.CreateIndex(
                name: "IX_customer_portal_sessions_customer_id",
                table: "customer_portal_sessions",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "ix_customer_portal_sessions_device",
                table: "customer_portal_sessions",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "ux_customer_portal_sessions_token",
                table: "customer_portal_sessions",
                column: "token_hash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_device_enrollment_codes_created_by_user_id",
                table: "device_enrollment_codes",
                column: "created_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_device_enrollment_codes_last_used_device_id",
                table: "device_enrollment_codes",
                column: "last_used_device_id");

            migrationBuilder.CreateIndex(
                name: "IX_device_enrollment_codes_revoked_by_user_id",
                table: "device_enrollment_codes",
                column: "revoked_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ux_device_enrollment_codes_hash",
                table: "device_enrollment_codes",
                column: "code_hash",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "customer_accounts");

            migrationBuilder.DropTable(
                name: "customer_otp_challenges");

            migrationBuilder.DropTable(
                name: "customer_portal_sessions");

            migrationBuilder.DropTable(
                name: "device_enrollment_codes");
        }
    }
}
