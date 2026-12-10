using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace GamingCafe.Api.Data.Migrations;

[DbContext(typeof(GamingCafeDbContext))]
[Migration("20261207140000_SessionInvoiceFinalization")]
public sealed class SessionInvoiceFinalization : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) =>
        migrationBuilder.Sql("""
            CREATE TABLE session_invoice_finalizations (
                id uuid PRIMARY KEY,
                session_id uuid NOT NULL REFERENCES gaming_sessions(id) ON DELETE RESTRICT,
                session_event_id bigint NOT NULL REFERENCES session_events(id) ON DELETE RESTRICT,
                terminal_status varchar(30) NOT NULL CHECK (terminal_status IN ('COMPLETED', 'CANCELLED')),
                reason text NOT NULL,
                completed_at_utc timestamptz NOT NULL,
                finalized_at_utc timestamptz NOT NULL,
                billing_policy varchar(64) NOT NULL,
                invoice_ids uuid[] NOT NULL,
                actor_user_id uuid,
                correlation_id uuid NOT NULL,
                CONSTRAINT uq_session_invoice_finalizations_session UNIQUE (session_id)
            );
            """);

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            LOCK TABLE session_invoice_finalizations IN ACCESS EXCLUSIVE MODE;
            DO $$
            BEGIN
                IF EXISTS (SELECT 1 FROM session_invoice_finalizations) THEN
                    RAISE EXCEPTION 'Downgrade would discard session invoice finalization history';
                END IF;
            END
            $$;
            """);
        migrationBuilder.DropTable("session_invoice_finalizations");
    }
}
