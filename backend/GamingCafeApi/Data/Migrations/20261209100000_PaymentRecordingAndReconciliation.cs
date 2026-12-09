using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

/// <summary>
/// M02 payment recording and reconciliation.
/// session_payments stays the append-only ledger (its immutability trigger is unchanged). This migration adds:
/// a request fingerprint for idempotent retries, a link from a refund / void / correction to the payment it acts on,
/// a VOID row type, database checks that a reversal never exceeds its payment and that M02 payments never overpay
/// an invoice, one immutable receipt per money-moving row, and immutable day-end reconciliation records.
/// </summary>
[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261209100000_PaymentRecordingAndReconciliation")]
public sealed class PaymentRecordingAndReconciliation : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            ALTER TABLE session_payments
                ADD COLUMN request_fingerprint varchar(64),
                ADD COLUMN related_payment_id uuid,
                ADD COLUMN reason varchar(500);
            ALTER TABLE session_payments
                ADD CONSTRAINT fk_session_payments_related FOREIGN KEY (related_payment_id) REFERENCES session_payments(id) ON DELETE RESTRICT,
                ADD CONSTRAINT ck_session_payments_fingerprint CHECK (request_fingerprint IS NULL OR request_fingerprint ~ '^[0-9a-f]{64}$'),
                ADD CONSTRAINT ck_session_payments_not_self CHECK (related_payment_id IS NULL OR related_payment_id <> id),
                ADD CONSTRAINT ck_session_payments_void_target CHECK (payment_type <> 'VOID' OR related_payment_id IS NOT NULL),
                ADD CONSTRAINT ck_session_payments_reversal_reason CHECK (related_payment_id IS NULL OR length(btrim(reason)) > 0);

            ALTER TABLE session_payments DROP CONSTRAINT IF EXISTS session_payments_payment_type_check;
            ALTER TABLE session_payments ADD CONSTRAINT session_payments_payment_type_check
                CHECK (payment_type IN ('INITIAL_PAYMENT', 'EXTENSION_PAYMENT', 'ADJUSTMENT', 'REFUND', 'VOID'));
            ALTER TABLE session_payments DROP CONSTRAINT IF EXISTS chk_payment_sign;
            ALTER TABLE session_payments ADD CONSTRAINT chk_payment_sign CHECK (
                (payment_type IN ('INITIAL_PAYMENT', 'EXTENSION_PAYMENT') AND amount > 0.00) OR
                (payment_type IN ('REFUND', 'VOID') AND amount < 0.00) OR
                (payment_type = 'ADJUSTMENT'));
            -- UPI and card money received must carry the transaction reference (rows recorded from now on).
            ALTER TABLE session_payments ADD CONSTRAINT ck_session_payments_digital_reference CHECK (
                payment_method NOT IN ('UPI', 'CARD') OR payment_status <> 'PAID' OR amount <= 0
                OR related_payment_id IS NOT NULL OR length(btrim(payment_reference)) > 0) NOT VALID;

            CREATE UNIQUE INDEX uq_session_payments_single_void ON session_payments (related_payment_id) WHERE payment_type = 'VOID';
            CREATE INDEX idx_session_payments_related ON session_payments (related_payment_id) WHERE related_payment_id IS NOT NULL;

            CREATE FUNCTION gcms_check_payment_ledger_row() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                target session_payments%ROWTYPE;
                remaining numeric(12,2);
                due numeric(12,2);
                settled numeric(12,2);
            BEGIN
                IF NEW.related_payment_id IS NOT NULL THEN
                    -- Lock the payment being reversed so two reversals of it cannot both pass this check.
                    SELECT * INTO target FROM session_payments WHERE id = NEW.related_payment_id FOR NO KEY UPDATE;
                    IF NOT FOUND THEN
                        RAISE EXCEPTION 'GCM02P: related payment % does not exist', NEW.related_payment_id USING ERRCODE = '23503';
                    END IF;
                    IF target.invoice_id <> NEW.invoice_id OR target.payment_method <> NEW.payment_method OR target.currency <> NEW.currency THEN
                        RAISE EXCEPTION 'GCM02P: a reversal must use the invoice, method and currency of the payment it reverses' USING ERRCODE = '23514';
                    END IF;
                    IF target.related_payment_id IS NOT NULL OR target.payment_status <> 'PAID' OR target.amount <= 0 THEN
                        RAISE EXCEPTION 'GCM02P: only a received payment can be refunded, voided or corrected' USING ERRCODE = '23514';
                    END IF;
                    SELECT target.amount + COALESCE(sum(amount), 0) INTO remaining FROM session_payments
                     WHERE related_payment_id = target.id AND payment_status IN ('PAID', 'REFUNDED');
                    IF remaining + NEW.amount < 0 THEN
                        RAISE EXCEPTION 'GCM02P: reversal of % exceeds the % left on payment %', -NEW.amount, remaining, target.id USING ERRCODE = '23514';
                    END IF;
                END IF;

                -- Money received through the M02 service (fingerprinted rows) may never take an invoice past what is due.
                IF NEW.request_fingerprint IS NOT NULL AND NEW.payment_status = 'PAID' AND NEW.amount > 0 THEN
                    SELECT total_amount INTO due FROM session_invoices WHERE id = NEW.invoice_id FOR NO KEY UPDATE;
                    SELECT due + COALESCE(sum(amount) FILTER (WHERE payment_type = 'ADJUSTMENT' AND related_payment_id IS NULL AND amount < 0 AND payment_status = 'PAID'), 0),
                           COALESCE(sum(amount) FILTER (WHERE payment_status IN ('PAID', 'REFUNDED') AND payment_type <> 'REFUND'
                               AND NOT (payment_type = 'ADJUSTMENT' AND related_payment_id IS NULL AND amount < 0 AND payment_status = 'PAID')), 0)
                      INTO due, settled
                      FROM session_payments WHERE invoice_id = NEW.invoice_id;
                    IF settled + NEW.amount > due THEN
                        RAISE EXCEPTION 'GCM02P: payment of % would overpay invoice % (due %, settled %)', NEW.amount, NEW.invoice_id, due, settled USING ERRCODE = '23514';
                    END IF;
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER trg_session_payments_ledger_check BEFORE INSERT ON session_payments
                FOR EACH ROW EXECUTE FUNCTION gcms_check_payment_ledger_row();

            CREATE SEQUENCE payment_receipt_number_seq AS bigint START WITH 1 INCREMENT BY 1;

            CREATE TABLE payment_receipts (
                id uuid PRIMARY KEY,
                receipt_number varchar(40) NOT NULL,
                payment_id uuid NOT NULL REFERENCES session_payments(id) ON DELETE RESTRICT,
                invoice_id uuid NOT NULL REFERENCES session_invoices(id) ON DELETE RESTRICT,
                receipt_type varchar(20) NOT NULL CHECK (receipt_type IN ('PAYMENT', 'REFUND', 'VOID', 'ADJUSTMENT')),
                amount numeric(10,2) NOT NULL CHECK (amount <> 0),
                currency varchar(10) NOT NULL,
                payment_method varchar(30) NOT NULL,
                payment_reference varchar(100),
                paid_at_utc timestamptz NOT NULL,
                issued_by_user_id uuid REFERENCES users(id) ON DELETE RESTRICT,
                invoice_total numeric(10,2) NOT NULL CHECK (invoice_total >= 0),
                amount_settled_after numeric(10,2) NOT NULL,
                amount_refunded_after numeric(10,2) NOT NULL CHECK (amount_refunded_after >= 0),
                outstanding_after numeric(10,2) NOT NULL CHECK (outstanding_after >= 0),
                issued_at_utc timestamptz NOT NULL,
                CONSTRAINT uq_payment_receipts_number UNIQUE (receipt_number),
                CONSTRAINT uq_payment_receipts_payment UNIQUE (payment_id),
                CONSTRAINT ck_payment_receipts_number CHECK (receipt_number ~ '^RCPT-[0-9]{8}-[0-9]{6,}$')
            );
            CREATE INDEX idx_payment_receipts_invoice ON payment_receipts (invoice_id);
            CREATE INDEX idx_payment_receipts_paid_at ON payment_receipts (paid_at_utc);

            -- A receipt must restate its payment exactly.
            CREATE FUNCTION gcms_check_payment_receipt() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                p session_payments%ROWTYPE;
                expected_type varchar(20);
            BEGIN
                SELECT * INTO p FROM session_payments WHERE id = NEW.payment_id;
                IF NOT FOUND THEN
                    RAISE EXCEPTION 'GCM02R: payment % does not exist', NEW.payment_id USING ERRCODE = '23503';
                END IF;
                IF p.invoice_id <> NEW.invoice_id OR p.amount <> NEW.amount OR p.currency <> NEW.currency
                   OR p.payment_method <> NEW.payment_method OR p.payment_reference IS DISTINCT FROM NEW.payment_reference
                   OR p.paid_at <> NEW.paid_at_utc THEN
                    RAISE EXCEPTION 'GCM02R: receipt % does not match payment %', NEW.receipt_number, p.id USING ERRCODE = '23514';
                END IF;
                IF p.payment_status NOT IN ('PAID', 'REFUNDED')
                   OR (p.payment_type = 'ADJUSTMENT' AND p.related_payment_id IS NULL AND p.amount < 0) THEN
                    RAISE EXCEPTION 'GCM02R: payment % moved no money and gets no receipt', p.id USING ERRCODE = '23514';
                END IF;
                expected_type := CASE
                       WHEN p.payment_type = 'REFUND' THEN 'REFUND'
                       WHEN p.payment_type = 'VOID' THEN 'VOID'
                       WHEN p.payment_type = 'ADJUSTMENT' AND p.related_payment_id IS NOT NULL THEN 'ADJUSTMENT'
                       ELSE 'PAYMENT' END;
                IF NEW.receipt_type <> expected_type THEN
                    RAISE EXCEPTION 'GCM02R: receipt type % does not match payment type %', NEW.receipt_type, p.payment_type USING ERRCODE = '23514';
                END IF;
                RETURN NEW;
            END;
            $$;
            CREATE TRIGGER trg_payment_receipts_check BEFORE INSERT ON payment_receipts
                FOR EACH ROW EXECUTE FUNCTION gcms_check_payment_receipt();

            CREATE TABLE payment_reconciliations (
                id uuid PRIMARY KEY,
                business_date date NOT NULL,
                time_zone varchar(64) NOT NULL,
                window_start_utc timestamptz NOT NULL,
                window_end_utc timestamptz NOT NULL,
                invoice_count integer NOT NULL CHECK (invoice_count >= 0),
                invoice_total numeric(12,2) NOT NULL,
                invoice_settled_total numeric(12,2) NOT NULL,
                invoice_outstanding_total numeric(12,2) NOT NULL CHECK (invoice_outstanding_total >= 0),
                payment_count integer NOT NULL CHECK (payment_count >= 0),
                payments_total numeric(12,2) NOT NULL,
                refunds_total numeric(12,2) NOT NULL,
                voids_total numeric(12,2) NOT NULL,
                adjustments_total numeric(12,2) NOT NULL,
                net_collected numeric(12,2) NOT NULL,
                receipt_count integer NOT NULL CHECK (receipt_count >= 0),
                receipts_total numeric(12,2) NOT NULL,
                payments_without_receipt integer NOT NULL CHECK (payments_without_receipt >= 0),
                cash_net numeric(12,2) NOT NULL,
                upi_net numeric(12,2) NOT NULL,
                card_net numeric(12,2) NOT NULL,
                other_net numeric(12,2) NOT NULL,
                shift_count integer NOT NULL CHECK (shift_count >= 0),
                opening_cash numeric(12,2) NOT NULL,
                cash_additions numeric(12,2) NOT NULL,
                cash_withdrawals numeric(12,2) NOT NULL,
                expected_closing_cash numeric(12,2) NOT NULL,
                counted_cash numeric(12,2) NOT NULL CHECK (counted_cash >= 0),
                cash_difference numeric(12,2) NOT NULL,
                status varchar(20) NOT NULL CHECK (status IN ('BALANCED', 'DISCREPANCY')),
                notes varchar(1000),
                reconciled_by_user_id uuid NOT NULL REFERENCES users(id) ON DELETE RESTRICT,
                reconciled_at_utc timestamptz NOT NULL,
                CONSTRAINT uq_payment_reconciliations_business_date UNIQUE (business_date),
                CONSTRAINT ck_payment_reconciliations_window CHECK (window_end_utc > window_start_utc),
                CONSTRAINT ck_payment_reconciliations_net CHECK (net_collected = payments_total - refunds_total - voids_total + adjustments_total),
                CONSTRAINT ck_payment_reconciliations_cash CHECK (cash_difference = counted_cash - expected_closing_cash),
                CONSTRAINT ck_payment_reconciliations_status CHECK (
                    (status = 'BALANCED') = (cash_difference = 0 AND receipts_total = net_collected AND payments_without_receipt = 0
                                             AND cash_net + upi_net + card_net + other_net = net_collected))
            );

            CREATE FUNCTION gcms_reject_payment_record_change() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'GCM02R: % rows are immutable', TG_TABLE_NAME USING ERRCODE = '55000';
            END;
            $$;
            CREATE TRIGGER trg_payment_receipts_immutable BEFORE UPDATE OR DELETE ON payment_receipts
                FOR EACH ROW EXECUTE FUNCTION gcms_reject_payment_record_change();
            CREATE TRIGGER trg_payment_reconciliations_immutable BEFORE UPDATE OR DELETE ON payment_reconciliations
                FOR EACH ROW EXECUTE FUNCTION gcms_reject_payment_record_change();
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            LOCK TABLE session_payments IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM payment_receipts) OR EXISTS (SELECT 1 FROM payment_reconciliations)
                   OR EXISTS (SELECT 1 FROM session_payments WHERE payment_type = 'VOID' OR related_payment_id IS NOT NULL OR reason IS NOT NULL OR request_fingerprint IS NOT NULL) THEN
                    RAISE EXCEPTION 'Downgrade would discard M02 payment history';
                END IF;
            END
            $$;
            DROP TABLE payment_reconciliations;
            DROP TABLE payment_receipts;
            DROP FUNCTION gcms_reject_payment_record_change();
            DROP FUNCTION gcms_check_payment_receipt();
            DROP SEQUENCE payment_receipt_number_seq;
            DROP TRIGGER trg_session_payments_ledger_check ON session_payments;
            DROP FUNCTION gcms_check_payment_ledger_row();
            DROP INDEX idx_session_payments_related;
            DROP INDEX uq_session_payments_single_void;
            ALTER TABLE session_payments
                DROP CONSTRAINT ck_session_payments_digital_reference,
                DROP CONSTRAINT chk_payment_sign,
                DROP CONSTRAINT session_payments_payment_type_check,
                DROP CONSTRAINT ck_session_payments_reversal_reason,
                DROP CONSTRAINT ck_session_payments_void_target,
                DROP CONSTRAINT ck_session_payments_not_self,
                DROP CONSTRAINT ck_session_payments_fingerprint,
                DROP CONSTRAINT fk_session_payments_related;
            ALTER TABLE session_payments
                ADD CONSTRAINT session_payments_payment_type_check
                    CHECK (payment_type IN ('INITIAL_PAYMENT', 'EXTENSION_PAYMENT', 'ADJUSTMENT', 'REFUND')),
                ADD CONSTRAINT chk_payment_sign CHECK (
                    (payment_type IN ('INITIAL_PAYMENT', 'EXTENSION_PAYMENT') AND amount > 0.00) OR
                    (payment_type = 'REFUND' AND amount < 0.00) OR
                    (payment_type = 'ADJUSTMENT'));
            ALTER TABLE session_payments DROP COLUMN reason, DROP COLUMN related_payment_id, DROP COLUMN request_fingerprint;
            """);
}
