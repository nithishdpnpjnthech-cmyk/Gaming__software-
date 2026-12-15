using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

/// <summary>
/// M02: one finalized invoice per completed session, with immutable line items.
/// Builds on session_invoice_finalizations (one completion record per session): a final invoice
/// references that record, copies the issued invoices' pricing and tax snapshots into line items,
/// and can never be updated or deleted afterwards.
/// </summary>
[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261208120000_SessionFinalInvoices")]
public sealed class SessionFinalInvoices : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE session_final_invoices (
                id uuid PRIMARY KEY,
                session_id uuid NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
                finalization_id uuid NOT NULL REFERENCES session_invoice_finalizations(id) ON DELETE RESTRICT,
                final_invoice_number varchar(40) NOT NULL,
                currency varchar(3) NOT NULL CHECK (currency ~ '^[A-Z]{3}$'),
                billing_policy varchar(64) NOT NULL,
                tax_method varchar(20) NOT NULL CHECK (tax_method IN ('INCLUSIVE', 'EXCLUSIVE', 'MIXED')),
                subtotal numeric(10,2) NOT NULL CHECK (subtotal >= 0),
                discount_amount numeric(10,2) NOT NULL CHECK (discount_amount >= 0),
                tax_amount numeric(10,2) NOT NULL CHECK (tax_amount >= 0),
                total_amount numeric(10,2) NOT NULL CHECK (total_amount >= 0),
                line_count integer NOT NULL CHECK (line_count > 0),
                session_completed_at_utc timestamptz NOT NULL,
                finalized_at_utc timestamptz NOT NULL,
                finalized_by_user_id uuid REFERENCES users(id) ON DELETE RESTRICT,
                finalization_source varchar(32) NOT NULL CHECK (finalization_source IN ('SESSION_COMPLETION', 'API')),
                CONSTRAINT uq_session_final_invoices_session UNIQUE (session_id),
                CONSTRAINT uq_session_final_invoices_finalization UNIQUE (finalization_id),
                CONSTRAINT uq_session_final_invoices_number UNIQUE (final_invoice_number),
                -- INCLUSIVE: tax is inside the total. EXCLUSIVE: tax is added on top. MIXED: lines differ, checked per line.
                CONSTRAINT ck_session_final_invoices_total CHECK (
                    (tax_method = 'INCLUSIVE' AND total_amount = subtotal - discount_amount)
                    OR (tax_method = 'EXCLUSIVE' AND total_amount = subtotal - discount_amount + tax_amount)
                    OR (tax_method = 'MIXED' AND total_amount BETWEEN subtotal - discount_amount AND subtotal - discount_amount + tax_amount)),
                CONSTRAINT ck_session_final_invoices_tax CHECK (tax_amount <= total_amount)
            );

            CREATE TABLE session_final_invoice_lines (
                id uuid PRIMARY KEY,
                final_invoice_id uuid NOT NULL REFERENCES session_final_invoices(id) ON DELETE RESTRICT,
                line_number integer NOT NULL CHECK (line_number > 0),
                source_invoice_id uuid NOT NULL REFERENCES session_invoices(id) ON DELETE RESTRICT,
                source_invoice_number varchar(100) NOT NULL,
                line_type varchar(20) NOT NULL CHECK (line_type IN ('SESSION', 'EXTENSION')),
                description varchar(200) NOT NULL CHECK (length(btrim(description)) > 0),
                quantity numeric(10,2) NOT NULL CHECK (quantity > 0),
                unit_price numeric(10,2) NOT NULL CHECK (unit_price >= 0),
                line_subtotal numeric(10,2) NOT NULL CHECK (line_subtotal >= 0),
                discount_amount numeric(10,2) NOT NULL CHECK (discount_amount >= 0),
                line_total numeric(10,2) NOT NULL CHECK (line_total >= 0),
                tax_method varchar(20) NOT NULL CHECK (tax_method IN ('INCLUSIVE', 'EXCLUSIVE')),
                tax_percentage numeric(5,2) NOT NULL CHECK (tax_percentage BETWEEN 0 AND 100),
                tax_amount numeric(10,2) NOT NULL CHECK (tax_amount >= 0),
                CONSTRAINT uq_session_final_invoice_lines_number UNIQUE (final_invoice_id, line_number),
                CONSTRAINT uq_session_final_invoice_lines_source UNIQUE (source_invoice_id),
                CONSTRAINT ck_session_final_invoice_lines_subtotal CHECK (line_subtotal = round(quantity * unit_price, 2)),
                CONSTRAINT ck_session_final_invoice_lines_total CHECK (line_total = line_subtotal - discount_amount
                    + CASE WHEN tax_method = 'EXCLUSIVE' THEN tax_amount ELSE 0 END),
                CONSTRAINT ck_session_final_invoice_lines_tax CHECK (tax_amount <= line_total)
            );

            -- Immutability: a finalized invoice and its lines are insert-only, for every client and role.
            CREATE FUNCTION gcms_reject_final_invoice_change() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'Finalized invoice records are immutable: % on % is not allowed', TG_OP, TG_TABLE_NAME
                    USING ERRCODE = 'GCM02';
            END
            $$;
            CREATE TRIGGER trg_session_final_invoices_immutable BEFORE UPDATE OR DELETE ON session_final_invoices
                FOR EACH ROW EXECUTE FUNCTION gcms_reject_final_invoice_change();
            CREATE TRIGGER trg_session_final_invoices_no_truncate BEFORE TRUNCATE ON session_final_invoices
                FOR EACH STATEMENT EXECUTE FUNCTION gcms_reject_final_invoice_change();
            CREATE TRIGGER trg_session_final_invoice_lines_immutable BEFORE UPDATE OR DELETE ON session_final_invoice_lines
                FOR EACH ROW EXECUTE FUNCTION gcms_reject_final_invoice_change();
            CREATE TRIGGER trg_session_final_invoice_lines_no_truncate BEFORE TRUNCATE ON session_final_invoice_lines
                FOR EACH STATEMENT EXECUTE FUNCTION gcms_reject_final_invoice_change();

            -- Consistency, checked at commit: the header matches its lines, every line comes from an
            -- invoice of the same session, and the session and its completion record are COMPLETED.
            CREATE FUNCTION gcms_check_final_invoice() RETURNS trigger LANGUAGE plpgsql AS $$
            DECLARE
                invoice_id uuid;
                header session_final_invoices%ROWTYPE;
                line_rows integer; max_line integer; foreign_lines integer;
                sum_subtotal numeric; sum_discount numeric; sum_tax numeric; sum_total numeric;
            BEGIN
                -- NEW.final_invoice_id exists only on line rows, so it is read only there.
                IF TG_TABLE_NAME = 'session_final_invoices' THEN
                    invoice_id := NEW.id;
                ELSE
                    invoice_id := NEW.final_invoice_id;
                END IF;
                SELECT * INTO header FROM session_final_invoices WHERE id = invoice_id;
                SELECT count(*), max(l.line_number), count(*) FILTER (WHERE i.session_id IS DISTINCT FROM header.session_id),
                       sum(l.line_subtotal), sum(l.discount_amount), sum(l.tax_amount), sum(l.line_total)
                  INTO line_rows, max_line, foreign_lines, sum_subtotal, sum_discount, sum_tax, sum_total
                  FROM session_final_invoice_lines l JOIN session_invoices i ON i.id = l.source_invoice_id
                 WHERE l.final_invoice_id = invoice_id;
                IF line_rows IS DISTINCT FROM header.line_count OR max_line IS DISTINCT FROM line_rows OR foreign_lines <> 0
                   OR sum_subtotal IS DISTINCT FROM header.subtotal OR sum_discount IS DISTINCT FROM header.discount_amount
                   OR sum_tax IS DISTINCT FROM header.tax_amount OR sum_total IS DISTINCT FROM header.total_amount THEN
                    RAISE EXCEPTION 'Final invoice % does not match its line items', header.final_invoice_number USING ERRCODE = 'GCM02';
                END IF;
                IF NOT EXISTS (SELECT 1 FROM session_invoice_finalizations f JOIN gaming_sessions s ON s.id = f.session_id
                               WHERE f.id = header.finalization_id AND f.session_id = header.session_id
                                 AND f.terminal_status = 'COMPLETED' AND s.session_status = 'COMPLETED') THEN
                    RAISE EXCEPTION 'Final invoice % requires a completed session', header.final_invoice_number USING ERRCODE = 'GCM02';
                END IF;
                RETURN NULL;
            END
            $$;
            CREATE CONSTRAINT TRIGGER trg_session_final_invoices_consistent AFTER INSERT ON session_final_invoices
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION gcms_check_final_invoice();
            CREATE CONSTRAINT TRIGGER trg_session_final_invoice_lines_consistent AFTER INSERT ON session_final_invoice_lines
                DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION gcms_check_final_invoice();

            -- The issued invoices behind a final invoice keep their pricing and tax snapshot. Status and
            -- payment progress may still change (cash confirmations, refunds); amounts may not.
            CREATE FUNCTION gcms_guard_finalized_source_invoice() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF (NEW.session_id, NEW.invoice_number, NEW.subtotal, NEW.discount_amount, NEW.tax_amount,
                    NEW.tax_percentage_snapshot, NEW.tax_method_snapshot, NEW.total_amount, NEW.currency)
                   IS DISTINCT FROM
                   (OLD.session_id, OLD.invoice_number, OLD.subtotal, OLD.discount_amount, OLD.tax_amount,
                    OLD.tax_percentage_snapshot, OLD.tax_method_snapshot, OLD.total_amount, OLD.currency)
                   AND EXISTS (SELECT 1 FROM session_final_invoice_lines WHERE source_invoice_id = OLD.id) THEN
                    RAISE EXCEPTION 'Invoice % is part of a finalized invoice; its amounts and tax snapshot cannot change', OLD.invoice_number
                        USING ERRCODE = 'GCM02';
                END IF;
                RETURN NEW;
            END
            $$;
            CREATE TRIGGER trg_session_invoices_finalized_snapshot BEFORE UPDATE ON session_invoices
                FOR EACH ROW EXECUTE FUNCTION gcms_guard_finalized_source_invoice();

            -- Settlement and reporting queries read payments by status over a time window.
            CREATE INDEX IF NOT EXISTS idx_session_transactions_status_created
                ON session_payments (payment_status, created_at DESC);
            """);

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            LOCK TABLE session_final_invoices IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM session_final_invoices) THEN
                    RAISE EXCEPTION 'Downgrade would discard finalized invoices';
                END IF;
            END
            $$;
            DROP INDEX IF EXISTS idx_session_transactions_status_created;
            DROP TRIGGER trg_session_invoices_finalized_snapshot ON session_invoices;
            DROP FUNCTION gcms_guard_finalized_source_invoice();
            DROP TABLE session_final_invoice_lines;
            DROP TABLE session_final_invoices;
            DROP FUNCTION gcms_check_final_invoice();
            DROP FUNCTION gcms_reject_final_invoice_change();
            """);
}
