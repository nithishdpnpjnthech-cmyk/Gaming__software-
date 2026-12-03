-- Additive migration: existing invoices remain unchanged and have an unknown rate snapshot.
ALTER TABLE session_invoices ADD COLUMN IF NOT EXISTS tax_percentage_snapshot NUMERIC(5, 2)
    CHECK (tax_percentage_snapshot IS NULL OR tax_percentage_snapshot BETWEEN 0 AND 100);
