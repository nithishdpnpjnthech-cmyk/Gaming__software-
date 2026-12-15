using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

/// <summary>
/// Adds the foreign keys that tables created by earlier, already-applied migrations were missing.
/// Purely additive: no column, table or index is renamed, retyped or dropped, and no row is changed.
/// Each constraint is added only after its own orphan check passes, so a database that already holds
/// a dangling reference stops here with the table, column and row count in the message (never row data).
/// <list type="bullet">
/// <item>session_invoice_finalizations.actor_user_id -> users(id): the staff user who ended the session. RESTRICT keeps the record of who finalized.</item>
/// <item>maintenance_audit_events.device_id -> devices(id): device-reported events. CASCADE like every other device telemetry/log table.</item>
/// <item>tournaments.winner_participant_id -> tournament_participants(id): SET NULL, so removing a participant clears the winner.</item>
/// <item>pos_stock_movements.reference_id -> pos_orders(id): only SALE movements set it, always to the order that sold the stock. RESTRICT keeps the stock ledger intact.</item>
/// </list>
/// uuid *_id columns that deliberately have no foreign key (correlation ids, polymorphic references, idempotency scope)
/// are listed with their reasons in M03SchemaAndIntegrityTests.
/// </summary>
[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261210120000_ReferentialIntegrityFollowUp")]
public sealed class ReferentialIntegrityFollowUp : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        SET LOCAL lock_timeout = '10s';
        SET LOCAL statement_timeout = '120s';

        DO $fk$
        DECLARE
            orphans bigint;
        BEGIN
            SELECT count(*) INTO orphans FROM session_invoice_finalizations f
            WHERE f.actor_user_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM users u WHERE u.id = f.actor_user_id);
            IF orphans > 0 THEN
                RAISE EXCEPTION 'session_invoice_finalizations.actor_user_id has % rows without a users row; fk_session_invoice_finalizations_actor_user not added.', orphans;
            END IF;

            SELECT count(*) INTO orphans FROM maintenance_audit_events e
            WHERE NOT EXISTS (SELECT 1 FROM devices d WHERE d.id = e.device_id);
            IF orphans > 0 THEN
                RAISE EXCEPTION 'maintenance_audit_events.device_id has % rows without a devices row; fk_maintenance_audit_events_device not added.', orphans;
            END IF;

            SELECT count(*) INTO orphans FROM tournaments t
            WHERE t.winner_participant_id IS NOT NULL
              AND NOT EXISTS (SELECT 1 FROM tournament_participants p WHERE p.id = t.winner_participant_id);
            IF orphans > 0 THEN
                RAISE EXCEPTION 'tournaments.winner_participant_id has % rows without a tournament_participants row; fk_tournaments_winner_participant not added.', orphans;
            END IF;

            SELECT count(*) INTO orphans FROM pos_stock_movements m
            WHERE m.reference_id IS NOT NULL AND NOT EXISTS (SELECT 1 FROM pos_orders o WHERE o.id = m.reference_id);
            IF orphans > 0 THEN
                RAISE EXCEPTION 'pos_stock_movements.reference_id has % rows without a pos_orders row; fk_pos_stock_movements_order not added.', orphans;
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fk_session_invoice_finalizations_actor_user'
                           AND conrelid = 'session_invoice_finalizations'::regclass) THEN
                ALTER TABLE session_invoice_finalizations
                    ADD CONSTRAINT fk_session_invoice_finalizations_actor_user
                    FOREIGN KEY (actor_user_id) REFERENCES users(id) ON DELETE RESTRICT;
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fk_maintenance_audit_events_device'
                           AND conrelid = 'maintenance_audit_events'::regclass) THEN
                ALTER TABLE maintenance_audit_events
                    ADD CONSTRAINT fk_maintenance_audit_events_device
                    FOREIGN KEY (device_id) REFERENCES devices(id) ON DELETE CASCADE;
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fk_tournaments_winner_participant'
                           AND conrelid = 'tournaments'::regclass) THEN
                ALTER TABLE tournaments
                    ADD CONSTRAINT fk_tournaments_winner_participant
                    FOREIGN KEY (winner_participant_id) REFERENCES tournament_participants(id) ON DELETE SET NULL;
            END IF;

            IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname = 'fk_pos_stock_movements_order'
                           AND conrelid = 'pos_stock_movements'::regclass) THEN
                ALTER TABLE pos_stock_movements
                    ADD CONSTRAINT fk_pos_stock_movements_order
                    FOREIGN KEY (reference_id) REFERENCES pos_orders(id) ON DELETE RESTRICT;
            END IF;
        END
        $fk$;
        """);

    // Dropping a constraint removes a rule, never data.
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        SET LOCAL lock_timeout = '10s';
        ALTER TABLE pos_stock_movements DROP CONSTRAINT IF EXISTS fk_pos_stock_movements_order;
        ALTER TABLE tournaments DROP CONSTRAINT IF EXISTS fk_tournaments_winner_participant;
        ALTER TABLE maintenance_audit_events DROP CONSTRAINT IF EXISTS fk_maintenance_audit_events_device;
        ALTER TABLE session_invoice_finalizations DROP CONSTRAINT IF EXISTS fk_session_invoice_finalizations_actor_user;
        """);
}
