using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261209140000_UserNotificationsAndCustomerWallets")]
public sealed class UserNotificationsAndCustomerWallets : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE user_notifications (
                id uuid PRIMARY KEY,
                recipient_user_id uuid NOT NULL REFERENCES users(id) ON DELETE CASCADE,
                source_outbox_id uuid NULL REFERENCES notification_outbox(id) ON DELETE SET NULL,
                title varchar(160) NOT NULL CHECK (btrim(title) <> ''),
                message text NOT NULL CHECK (btrim(message) <> ''),
                notification_type varchar(64) NOT NULL CHECK (btrim(notification_type) <> ''),
                entity_type varchar(64) NULL,
                entity_id uuid NULL,
                metadata_json text NULL,
                status varchar(20) NOT NULL DEFAULT 'UNREAD' CHECK (status IN ('UNREAD', 'READ')),
                is_read boolean NOT NULL DEFAULT false,
                created_at_utc timestamptz NOT NULL DEFAULT now(),
                read_at_utc timestamptz NULL,
                CONSTRAINT uq_user_notifications_outbox_recipient UNIQUE (source_outbox_id, recipient_user_id),
                CONSTRAINT ck_user_notifications_read_consistency CHECK (
                    (is_read = false AND status = 'UNREAD' AND read_at_utc IS NULL)
                    OR (is_read = true AND status = 'READ' AND read_at_utc IS NOT NULL))
            );

            CREATE INDEX idx_user_notifications_recipient_status_created
                ON user_notifications (recipient_user_id, is_read, created_at_utc DESC);

            CREATE TABLE customer_wallets (
                id uuid PRIMARY KEY,
                customer_id uuid NOT NULL REFERENCES customers(id) ON DELETE RESTRICT,
                currency varchar(10) NOT NULL DEFAULT 'INR' CHECK (currency ~ '^[A-Z]{3}$'),
                balance numeric(12,2) NOT NULL DEFAULT 0.00 CHECK (balance >= 0),
                status varchar(20) NOT NULL DEFAULT 'ACTIVE' CHECK (status IN ('ACTIVE', 'FROZEN')),
                created_at_utc timestamptz NOT NULL DEFAULT now(),
                updated_at_utc timestamptz NOT NULL DEFAULT now(),
                row_version integer NOT NULL DEFAULT 1,
                CONSTRAINT uq_customer_wallets_customer UNIQUE (customer_id)
            );

            CREATE TABLE wallet_transactions (
                id uuid PRIMARY KEY,
                wallet_id uuid NOT NULL REFERENCES customer_wallets(id) ON DELETE RESTRICT,
                customer_id uuid NOT NULL REFERENCES customers(id) ON DELETE RESTRICT,
                transaction_type varchar(24) NOT NULL CHECK (transaction_type IN ('TOP_UP', 'DEBIT', 'REFUND', 'REVERSAL')),
                amount numeric(12,2) NOT NULL CHECK (amount > 0),
                balance_before numeric(12,2) NOT NULL CHECK (balance_before >= 0),
                balance_after numeric(12,2) NOT NULL CHECK (balance_after >= 0),
                currency varchar(10) NOT NULL DEFAULT 'INR' CHECK (currency ~ '^[A-Z]{3}$'),
                payment_method varchar(20) NOT NULL DEFAULT 'WALLET' CHECK (payment_method IN ('CASH', 'WALLET')),
                reference_code varchar(100) NULL,
                reason varchar(300) NULL,
                idempotency_key varchar(120) NOT NULL CHECK (btrim(idempotency_key) <> ''),
                invoice_id uuid NULL REFERENCES session_invoices(id) ON DELETE RESTRICT,
                session_id uuid NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
                session_payment_id uuid NULL REFERENCES session_payments(id) ON DELETE RESTRICT,
                related_wallet_transaction_id uuid NULL REFERENCES wallet_transactions(id) ON DELETE RESTRICT,
                recorded_by_user_id uuid NULL REFERENCES users(id) ON DELETE SET NULL,
                created_at_utc timestamptz NOT NULL DEFAULT now(),
                CONSTRAINT uq_wallet_transactions_wallet_idempotency UNIQUE (wallet_id, idempotency_key),
                CONSTRAINT ck_wallet_transactions_balance_math CHECK (
                    (transaction_type IN ('TOP_UP', 'REFUND', 'REVERSAL') AND balance_after = balance_before + amount)
                    OR (transaction_type = 'DEBIT' AND balance_after = balance_before - amount))
            );

            CREATE INDEX idx_wallet_transactions_wallet_created
                ON wallet_transactions (wallet_id, created_at_utc DESC);
            CREATE INDEX idx_wallet_transactions_invoice
                ON wallet_transactions (invoice_id)
                WHERE invoice_id IS NOT NULL;
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            DROP TABLE IF EXISTS wallet_transactions;
            DROP TABLE IF EXISTS customer_wallets;
            DROP TABLE IF EXISTS user_notifications;
            """);
}

