-- ============================================================================
-- Gaming Cafe Management System (GCMS)
-- Phase 21: Business Schema Rollback Script
-- File: 04_business_session_schema_rollback.sql
-- ============================================================================
-- Safely tears down the Phase 21 business tables in reverse dependency order.
-- Leaves all original 17 infrastructure tables in 01_schema.sql 100% intact.
-- ============================================================================

BEGIN;

-- 1. Drop Immutability Triggers and Functions
DROP TRIGGER IF EXISTS trg_session_payments_immutability ON session_payments;
DROP FUNCTION IF EXISTS fn_protect_session_payments_immutability();

DROP TRIGGER IF EXISTS trg_session_transactions_immutability ON session_transactions;
DROP FUNCTION IF EXISTS fn_protect_session_transactions_immutability();

-- 2. Drop Business Tables and Views in Reverse Dependency Order
DROP VIEW IF EXISTS session_transactions CASCADE;
DROP TABLE IF EXISTS session_events CASCADE;
DROP TABLE IF EXISTS session_payments CASCADE;
DROP TABLE IF EXISTS session_invoices CASCADE;
DROP TABLE IF EXISTS session_transactions CASCADE;
DROP TABLE IF EXISTS session_extension_requests CASCADE;
DROP TABLE IF EXISTS gaming_sessions CASCADE;
DROP TABLE IF EXISTS session_packages CASCADE;
DROP TABLE IF EXISTS session_rates CASCADE;
DROP TABLE IF EXISTS customers CASCADE;

COMMIT;
