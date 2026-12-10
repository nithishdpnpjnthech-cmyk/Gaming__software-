using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261208102000_MembershipAndWalletsFoundation")]
public sealed class MembershipAndWalletsFoundation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            SET LOCAL lock_timeout = '5s';

            CREATE TABLE IF NOT EXISTS membership_plans (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31' REFERENCES branches(id) ON DELETE RESTRICT,
                code varchar(32) NOT NULL CHECK (btrim(code) <> '' AND code = upper(btrim(code))),
                name varchar(100) NOT NULL CHECK (btrim(name) <> ''),
                description text NULL,
                monthly_price numeric(10, 2) NOT NULL CHECK (monthly_price >= 0),
                discount_percent numeric(5, 2) NOT NULL DEFAULT 0 CHECK (discount_percent BETWEEN 0 AND 100),
                included_minutes integer NOT NULL DEFAULT 0 CHECK (included_minutes >= 0),
                rollover_enabled boolean NOT NULL DEFAULT false,
                is_active boolean NOT NULL DEFAULT true,
                created_at_utc timestamptz NOT NULL DEFAULT now(),
                updated_at_utc timestamptz NOT NULL DEFAULT now(),
                CONSTRAINT uq_membership_plans_branch_code UNIQUE (branch_id, code)
            );
            CREATE INDEX IF NOT EXISTS idx_membership_plans_branch ON membership_plans(branch_id);

            CREATE TABLE IF NOT EXISTS customer_memberships (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31' REFERENCES branches(id) ON DELETE RESTRICT,
                customer_id uuid NOT NULL REFERENCES customers(id) ON DELETE RESTRICT,
                plan_id uuid NOT NULL REFERENCES membership_plans(id) ON DELETE RESTRICT,
                status varchar(20) NOT NULL CHECK (status IN ('ACTIVE', 'EXPIRED', 'CANCELLED')),
                starts_at_utc timestamptz NOT NULL,
                expires_at_utc timestamptz NOT NULL CHECK (expires_at_utc > starts_at_utc),
                remaining_included_minutes integer NOT NULL DEFAULT 0 CHECK (remaining_included_minutes >= 0),
                assigned_by_user_id uuid NULL REFERENCES users(id) ON DELETE SET NULL,
                created_at_utc timestamptz NOT NULL DEFAULT now(),
                updated_at_utc timestamptz NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS idx_customer_memberships_customer ON customer_memberships(customer_id, status);
            CREATE INDEX IF NOT EXISTS idx_customer_memberships_branch ON customer_memberships(branch_id);
            CREATE UNIQUE INDEX IF NOT EXISTS uq_customer_memberships_active_customer ON customer_memberships(customer_id) WHERE status = 'ACTIVE';

            CREATE TABLE IF NOT EXISTS wallet_accounts (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31' REFERENCES branches(id) ON DELETE RESTRICT,
                customer_id uuid NOT NULL REFERENCES customers(id) ON DELETE RESTRICT,
                balance numeric(12, 2) NOT NULL DEFAULT 0 CHECK (balance >= 0),
                currency varchar(10) NOT NULL DEFAULT 'INR',
                created_at_utc timestamptz NOT NULL DEFAULT now(),
                updated_at_utc timestamptz NOT NULL DEFAULT now(),
                CONSTRAINT uq_wallet_accounts_customer UNIQUE (customer_id)
            );
            CREATE INDEX IF NOT EXISTS idx_wallet_accounts_branch ON wallet_accounts(branch_id);

            CREATE TABLE IF NOT EXISTS wallet_transactions (
                id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
                branch_id uuid NOT NULL DEFAULT '8d96b9bb-59c0-4ec9-8516-8fd899b79f31' REFERENCES branches(id) ON DELETE RESTRICT,
                wallet_id uuid NOT NULL REFERENCES wallet_accounts(id) ON DELETE RESTRICT,
                customer_id uuid NOT NULL REFERENCES customers(id) ON DELETE RESTRICT,
                transaction_type varchar(20) NOT NULL CHECK (transaction_type IN ('TOPUP', 'DEBIT', 'REFUND', 'ADJUSTMENT')),
                amount numeric(12, 2) NOT NULL CHECK (amount <> 0),
                balance_after numeric(12, 2) NOT NULL CHECK (balance_after >= 0),
                payment_method varchar(30) NOT NULL DEFAULT 'CASH',
                reference_type varchar(50) NULL,
                reference_id uuid NULL,
                idempotency_key varchar(128) NOT NULL,
                notes varchar(300) NULL,
                recorded_by_user_id uuid NULL REFERENCES users(id) ON DELETE SET NULL,
                created_at_utc timestamptz NOT NULL DEFAULT now(),
                CONSTRAINT uq_wallet_transactions_idempotency UNIQUE (idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS idx_wallet_transactions_customer_time ON wallet_transactions(customer_id, created_at_utc DESC);
            CREATE INDEX IF NOT EXISTS idx_wallet_transactions_branch ON wallet_transactions(branch_id);
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE wallet_transactions, wallet_accounts, customer_memberships, membership_plans IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM wallet_transactions) OR EXISTS (SELECT 1 FROM wallet_accounts)
                   OR EXISTS (SELECT 1 FROM customer_memberships) OR EXISTS (SELECT 1 FROM membership_plans) THEN
                    RAISE EXCEPTION 'Downgrade would discard wallet or membership records';
                END IF;
            END
            $$;
            DROP TABLE IF EXISTS wallet_transactions;
            DROP TABLE IF EXISTS wallet_accounts;
            DROP TABLE IF EXISTS customer_memberships;
            DROP TABLE IF EXISTS membership_plans;
            """);
    }
}
