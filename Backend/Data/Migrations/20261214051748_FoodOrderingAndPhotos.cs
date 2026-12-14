using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GamingCafe.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class FoodOrderingAndPhotos : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "food_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    pos_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    wallet_transaction_id = table.Column<Guid>(type: "uuid", nullable: false),
                    refund_wallet_transaction_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_orders", x => x.id);
                    table.CheckConstraint("ck_food_orders_status", "status IN ('NEW','PREPARING','READY','DELIVERED','CANCELLED')");
                    table.ForeignKey(
                        name: "FK_food_orders_customers_customer_id",
                        column: x => x.customer_id,
                        principalTable: "customers",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_orders_devices_device_id",
                        column: x => x.device_id,
                        principalTable: "devices",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_orders_gaming_sessions_session_id",
                        column: x => x.session_id,
                        principalTable: "gaming_sessions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_orders_pos_orders_pos_order_id",
                        column: x => x.pos_order_id,
                        principalTable: "pos_orders",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_orders_users_updated_by_user_id",
                        column: x => x.updated_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_orders_wallet_transactions_refund_wallet_transaction_id",
                        column: x => x.refund_wallet_transaction_id,
                        principalTable: "wallet_transactions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_food_orders_wallet_transactions_wallet_transaction_id",
                        column: x => x.wallet_transaction_id,
                        principalTable: "wallet_transactions",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "food_product_images",
                columns: table => new
                {
                    product_id = table.Column<Guid>(type: "uuid", nullable: false),
                    image = table.Column<byte[]>(type: "bytea", nullable: false),
                    thumbnail = table.Column<byte[]>(type: "bytea", nullable: false),
                    width = table.Column<int>(type: "integer", nullable: false),
                    height = table.Column<int>(type: "integer", nullable: false),
                    version = table.Column<Guid>(type: "uuid", nullable: false),
                    updated_at_utc = table.Column<DateTime>(type: "timestamptz", nullable: false),
                    updated_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_food_product_images", x => x.product_id);
                    table.ForeignKey(
                        name: "FK_food_product_images_pos_products_product_id",
                        column: x => x.product_id,
                        principalTable: "pos_products",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_food_product_images_users_updated_by_user_id",
                        column: x => x.updated_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_customer_id",
                table: "food_orders",
                column: "customer_id");

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_device_id",
                table: "food_orders",
                column: "device_id");

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_refund_wallet_transaction_id",
                table: "food_orders",
                column: "refund_wallet_transaction_id");

            migrationBuilder.CreateIndex(
                name: "ix_food_orders_session",
                table: "food_orders",
                column: "session_id");

            migrationBuilder.CreateIndex(
                name: "ix_food_orders_status",
                table: "food_orders",
                column: "status");

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_updated_by_user_id",
                table: "food_orders",
                column: "updated_by_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_food_orders_wallet_transaction_id",
                table: "food_orders",
                column: "wallet_transaction_id");

            migrationBuilder.CreateIndex(
                name: "ux_food_orders_key",
                table: "food_orders",
                column: "idempotency_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_food_orders_pos_order",
                table: "food_orders",
                column: "pos_order_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_food_product_images_updated_by_user_id",
                table: "food_product_images",
                column: "updated_by_user_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "food_orders");

            migrationBuilder.DropTable(
                name: "food_product_images");
        }
    }
}
