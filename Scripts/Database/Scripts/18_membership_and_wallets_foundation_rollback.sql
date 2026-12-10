-- Rollback for Stage 18: Membership plans and wallets foundation.
BEGIN;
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
COMMIT;
