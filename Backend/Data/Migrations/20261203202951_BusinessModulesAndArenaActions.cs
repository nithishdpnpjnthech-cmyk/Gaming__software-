using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261203202951_BusinessModulesAndArenaActions")]
public sealed class BusinessModulesAndArenaActions : Migration
{
    protected override void Up(MigrationBuilder migration)
    {
        migration.Sql("""
            CREATE TABLE IF NOT EXISTS cash_drawer_shifts (
                id uuid PRIMARY KEY,
                opened_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                closed_by_user_id uuid REFERENCES users(id) ON DELETE RESTRICT,
                opening_balance numeric(10,2) NOT NULL CHECK (opening_balance >= 0),
                expected_closing_cash numeric(10,2) NOT NULL DEFAULT 0,
                actual_closing_cash numeric(10,2),
                discrepancy numeric(10,2),
                status varchar(20) NOT NULL CHECK (status IN ('OPEN', 'CLOSED')),
                notes varchar(500),
                opened_at_utc timestamptz NOT NULL DEFAULT NOW(),
                closed_at_utc timestamptz
            );
            CREATE UNIQUE INDEX IF NOT EXISTS ux_cash_drawer_shifts_single_open ON cash_drawer_shifts (status) WHERE status = 'OPEN';

            CREATE TABLE IF NOT EXISTS cash_drawer_movements (
                id uuid PRIMARY KEY,
                shift_id uuid NOT NULL REFERENCES cash_drawer_shifts(id) ON DELETE CASCADE,
                movement_type varchar(20) NOT NULL CHECK (movement_type IN ('ADDITION', 'WITHDRAWAL', 'PAYMENT')),
                amount numeric(10,2) NOT NULL CHECK (amount > 0),
                reason varchar(300) NOT NULL,
                recorded_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                occurred_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS expense_categories (
                id uuid PRIMARY KEY,
                name varchar(100) NOT NULL UNIQUE,
                is_active boolean NOT NULL DEFAULT TRUE,
                created_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS expenses (
                id uuid PRIMARY KEY,
                category_id uuid NOT NULL REFERENCES expense_categories(id) ON DELETE RESTRICT,
                amount numeric(10,2) NOT NULL CHECK (amount > 0),
                description varchar(400) NOT NULL,
                expense_date_utc timestamptz NOT NULL,
                staff_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                status varchar(20) NOT NULL CHECK (status IN ('RECORDED', 'REVERSED')),
                reversed_by_user_id uuid REFERENCES users(id) ON DELETE RESTRICT,
                reversal_reason varchar(300),
                reversed_at_utc timestamptz,
                created_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS offers (
                id uuid PRIMARY KEY,
                name varchar(150) NOT NULL,
                code varchar(50) NOT NULL UNIQUE,
                discount_type varchar(20) NOT NULL CHECK (discount_type IN ('PERCENTAGE', 'FIXED')),
                discount_value numeric(10,2) NOT NULL CHECK (discount_value > 0),
                valid_from_utc timestamptz NOT NULL,
                valid_to_utc timestamptz NOT NULL,
                is_active boolean NOT NULL DEFAULT TRUE,
                created_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                created_at_utc timestamptz NOT NULL DEFAULT NOW(),
                updated_at_utc timestamptz NOT NULL DEFAULT NOW(),
                CHECK (valid_to_utc >= valid_from_utc)
            );

            CREATE TABLE IF NOT EXISTS offer_applications (
                id uuid PRIMARY KEY,
                offer_id uuid NOT NULL REFERENCES offers(id) ON DELETE RESTRICT,
                invoice_id uuid NOT NULL UNIQUE REFERENCES session_invoices(id) ON DELETE RESTRICT,
                discount_amount numeric(10,2) NOT NULL CHECK (discount_amount >= 0),
                applied_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                applied_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS pos_categories (
                id uuid PRIMARY KEY,
                name varchar(100) NOT NULL UNIQUE,
                is_active boolean NOT NULL DEFAULT TRUE,
                created_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS pos_products (
                id uuid PRIMARY KEY,
                category_id uuid NOT NULL REFERENCES pos_categories(id) ON DELETE RESTRICT,
                name varchar(150) NOT NULL,
                selling_price numeric(10,2) NOT NULL CHECK (selling_price >= 0),
                stock_quantity integer NOT NULL CHECK (stock_quantity >= 0),
                is_available boolean NOT NULL DEFAULT TRUE,
                created_at_utc timestamptz NOT NULL DEFAULT NOW(),
                updated_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS pos_orders (
                id uuid PRIMARY KEY,
                order_number varchar(40) NOT NULL UNIQUE,
                customer_id uuid REFERENCES customers(id) ON DELETE SET NULL,
                session_id uuid REFERENCES gaming_sessions(id) ON DELETE SET NULL,
                total_amount numeric(10,2) NOT NULL CHECK (total_amount >= 0),
                payment_method varchar(30) NOT NULL,
                payment_status varchar(20) NOT NULL CHECK (payment_status IN ('PAID', 'CANCELLED')),
                created_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                cancelled_by_user_id uuid REFERENCES users(id) ON DELETE RESTRICT,
                cancellation_reason varchar(300),
                created_at_utc timestamptz NOT NULL DEFAULT NOW(),
                cancelled_at_utc timestamptz
            );

            CREATE TABLE IF NOT EXISTS pos_order_items (
                id uuid PRIMARY KEY,
                order_id uuid NOT NULL REFERENCES pos_orders(id) ON DELETE CASCADE,
                product_id uuid NOT NULL REFERENCES pos_products(id) ON DELETE RESTRICT,
                product_name_snapshot varchar(150) NOT NULL,
                unit_price_snapshot numeric(10,2) NOT NULL,
                quantity integer NOT NULL CHECK (quantity > 0),
                line_total numeric(10,2) NOT NULL CHECK (line_total >= 0)
            );

            CREATE TABLE IF NOT EXISTS pos_stock_movements (
                id uuid PRIMARY KEY,
                product_id uuid NOT NULL REFERENCES pos_products(id) ON DELETE RESTRICT,
                movement_type varchar(20) NOT NULL CHECK (movement_type IN ('SALE', 'RESTOCK', 'ADJUSTMENT', 'REVERSAL')),
                quantity_delta integer NOT NULL,
                reference_id uuid,
                reason varchar(300) NOT NULL,
                recorded_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                occurred_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS station_bookings (
                id uuid PRIMARY KEY,
                customer_id uuid NOT NULL REFERENCES customers(id) ON DELETE RESTRICT,
                device_id uuid NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
                start_time_utc timestamptz NOT NULL,
                duration_minutes integer NOT NULL CHECK (duration_minutes > 0),
                end_time_utc timestamptz NOT NULL,
                status varchar(20) NOT NULL CHECK (status IN ('PENDING', 'CONFIRMED', 'CANCELLED', 'CONVERTED')),
                converted_session_id uuid REFERENCES gaming_sessions(id) ON DELETE SET NULL,
                notes varchar(400),
                created_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                created_at_utc timestamptz NOT NULL DEFAULT NOW(),
                updated_at_utc timestamptz NOT NULL DEFAULT NOW(),
                CHECK (end_time_utc > start_time_utc)
            );

            CREATE TABLE IF NOT EXISTS games (
                id uuid PRIMARY KEY,
                title varchar(150) NOT NULL,
                category varchar(80) NOT NULL,
                publisher varchar(120),
                is_available boolean NOT NULL DEFAULT TRUE,
                created_at_utc timestamptz NOT NULL DEFAULT NOW(),
                updated_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS game_devices (
                game_id uuid NOT NULL REFERENCES games(id) ON DELETE CASCADE,
                device_id uuid NOT NULL REFERENCES devices(id) ON DELETE CASCADE,
                PRIMARY KEY (game_id, device_id)
            );

            CREATE TABLE IF NOT EXISTS tournaments (
                id uuid PRIMARY KEY,
                name varchar(150) NOT NULL,
                game_id uuid NOT NULL REFERENCES games(id) ON DELETE RESTRICT,
                scheduled_at_utc timestamptz NOT NULL,
                max_participants integer NOT NULL CHECK (max_participants > 0),
                status varchar(20) NOT NULL CHECK (status IN ('SCHEDULED', 'OPEN', 'IN_PROGRESS', 'COMPLETED', 'CANCELLED')),
                winner_participant_id uuid,
                result_notes varchar(500),
                created_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                created_at_utc timestamptz NOT NULL DEFAULT NOW(),
                updated_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS tournament_participants (
                id uuid PRIMARY KEY,
                tournament_id uuid NOT NULL REFERENCES tournaments(id) ON DELETE CASCADE,
                customer_id uuid REFERENCES customers(id) ON DELETE SET NULL,
                participant_name varchar(120) NOT NULL,
                placement integer,
                score_notes varchar(250),
                registered_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS session_transfers (
                id uuid PRIMARY KEY,
                session_id uuid NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
                from_device_id uuid NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
                to_device_id uuid NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
                transferred_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                reason varchar(300),
                transferred_at_utc timestamptz NOT NULL DEFAULT NOW()
            );

            CREATE TABLE IF NOT EXISTS player_messages (
                id uuid PRIMARY KEY,
                device_id uuid NOT NULL REFERENCES devices(id) ON DELETE RESTRICT,
                session_id uuid REFERENCES gaming_sessions(id) ON DELETE SET NULL,
                message_text varchar(500) NOT NULL,
                delivery_status varchar(20) NOT NULL CHECK (delivery_status IN ('DELIVERED', 'FAILED')),
                failure_reason varchar(300),
                sent_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                sent_at_utc timestamptz NOT NULL DEFAULT NOW()
            );
            """);
    }

    protected override void Down(MigrationBuilder migration) => migration.Sql("""
        DROP TABLE IF EXISTS player_messages;
        DROP TABLE IF EXISTS session_transfers;
        DROP TABLE IF EXISTS tournament_participants;
        DROP TABLE IF EXISTS tournaments;
        DROP TABLE IF EXISTS game_devices;
        DROP TABLE IF EXISTS games;
        DROP TABLE IF EXISTS station_bookings;
        DROP TABLE IF EXISTS pos_stock_movements;
        DROP TABLE IF EXISTS pos_order_items;
        DROP TABLE IF EXISTS pos_orders;
        DROP TABLE IF EXISTS pos_products;
        DROP TABLE IF EXISTS pos_categories;
        DROP TABLE IF EXISTS offer_applications;
        DROP TABLE IF EXISTS offers;
        DROP TABLE IF EXISTS expenses;
        DROP TABLE IF EXISTS expense_categories;
        DROP TABLE IF EXISTS cash_drawer_movements;
        DROP TABLE IF EXISTS cash_drawer_shifts;
        """);
}
