using System.Data;
using Microsoft.EntityFrameworkCore;

namespace GamingCafe.Api.Data;

public sealed record SchemaCompatibilityResult(bool Compatible, string Message);

/// <summary>Read-only schema checks. This service never applies migrations.</summary>
public sealed class DatabaseSchemaCompatibility(GamingCafeDbContext db, IHostEnvironment environment, ILogger<DatabaseSchemaCompatibility> logger)
{
    public async Task<SchemaCompatibilityResult> CheckAsync(CancellationToken ct = default)
    {
        if (db.Database.IsInMemory() && !environment.IsProduction())
            return new(true, "Development in-memory database.");
        try
        {
            if (!db.Database.IsNpgsql() || !await db.Database.CanConnectAsync(ct))
                return new(false, "PostgreSQL is unavailable or not configured.");
            var pending = (await db.Database.GetPendingMigrationsAsync(ct)).ToArray();
            if (pending.Length > 0)
                return new(false, PendingMigrationMessage(db.Database.GetDbConnection().Database, pending));
            await db.Database.OpenConnectionAsync(ct);
            try
            {
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = """
                    SELECT kind || '.' || name FROM (
                      SELECT 'table' AS kind, name FROM (VALUES
                        ('roles'),('permissions'),('users'),('user_roles'),('role_permissions'),('audit_logs'),('system_settings'),
                        ('devices'),('device_credentials'),('device_status'),('device_connection_logs'),('device_commands'),
                        ('gaming_sessions'),('session_events'),('session_operations'),('session_extension_requests'),('customers'),('session_rates'),('session_packages'),
                        ('session_invoices'),('session_invoice_finalizations'),('session_final_invoices'),('session_final_invoice_lines'),('session_payments'),('branches'),('stations'),('notification_outbox'),
                        ('pc_layouts'),('pc_stations'),('device_telemetry'),('maintenance_audit_events'),
                        ('cash_drawer_shifts'),('cash_drawer_movements'),('expense_categories'),('expenses'),('offers'),
                        ('offer_applications'),('pos_categories'),('pos_products'),('pos_orders'),('pos_order_items'),
                        ('pos_stock_movements'),('station_bookings'),('games'),('game_devices'),('tournaments'),
                        ('tournament_participants'),('session_transfers'),('player_messages'),
                        ('user_notifications'),('customer_wallets'),('wallet_transactions'),
                        ('staff_refresh_tokens')) AS tables(name)
                      WHERE to_regclass(format('%I.%I', current_schema(), name)) IS NULL
                      UNION ALL
                      SELECT 'column', expected.table_name || '.' || expected.column_name FROM (VALUES
                        ('users','branch_id'),('users','token_version'),
                        ('devices','branch_id'),('devices','enrollment_revision'),('devices','maintenance_until_utc'),
                        ('devices','is_maintenance'),('devices','maintenance_reason'),('devices','desired_kiosk_state'),
                        ('devices','observed_kiosk_state'),('devices','kiosk_state_updated_at_utc'),
                        ('device_status','observation_epoch'),('device_status','maintenance_expires_at_utc'),
                        ('notification_outbox','status'),('notification_outbox','next_attempt_at_utc'),
                        ('pc_layouts','revision'),('device_telemetry','payload'),
                        ('gaming_sessions','station_id'),('gaming_sessions','branch_id'),('customers','branch_id'),
                        ('session_rates','branch_id'),('session_packages','branch_id'),('session_invoices','tax_percentage_snapshot'),
                        ('cash_drawer_shifts','branch_id'),('expenses','branch_id'),
                        ('pos_products','branch_id'),('pos_orders','branch_id'),('station_bookings','branch_id')
                        ,('game_devices','executable_path'),('game_devices','working_directory'),('game_devices','launch_arguments_json'),
                        ('device_commands','payload_json')
                      ) AS expected(table_name,column_name)
                      WHERE NOT EXISTS (SELECT 1 FROM information_schema.columns c WHERE c.table_schema=current_schema()
                        AND c.table_name=expected.table_name AND c.column_name=expected.column_name)
                      UNION ALL
                      SELECT 'index', name FROM (VALUES ('uq_single_active_session_per_device'),
                        ('uq_single_active_session_per_station'),('uq_stations_device'),('pk_session_operations'),
                        ('uq_device_commands_completion_session'),('idx_device_commands_completion_due'),
                        ('uq_session_invoice_finalizations_session'),
                        ('uq_session_final_invoices_session'),('uq_session_final_invoice_lines_source')) AS required(name)
                      WHERE NOT EXISTS (SELECT 1 FROM pg_index i WHERE i.indexrelid=to_regclass(format('%I.%I',current_schema(),name)) AND i.indisvalid)
                      UNION ALL
                      SELECT 'trigger', expected.name FROM (VALUES ('devices','trg_devices_sync_station'),
                        ('stations','trg_stations_guard_link'),('gaming_sessions','trg_gaming_sessions_resolve_station'),
                        ('session_final_invoices','trg_session_final_invoices_immutable'),('session_final_invoice_lines','trg_session_final_invoice_lines_immutable'),
                        ('session_invoices','trg_session_invoices_finalized_snapshot')) AS expected(table_name,name)
                      WHERE NOT EXISTS (SELECT 1 FROM pg_trigger t WHERE t.tgrelid=to_regclass(format('%I.%I',current_schema(),expected.table_name))
                        AND t.tgname=expected.name AND NOT t.tgisinternal AND t.tgenabled IN ('O','A'))
                      UNION ALL
                      SELECT 'constraint', expected.table_name || '.' || expected.name FROM (VALUES
                        ('device_commands','device_commands_command_status_check'),
                        ('device_command_logs','device_command_logs_event_type_check')) AS expected(table_name,name)
                      WHERE NOT EXISTS (SELECT 1 FROM pg_constraint c
                        WHERE c.conrelid=to_regclass(format('%I.%I',current_schema(),expected.table_name))
                          AND c.conname=expected.name AND c.convalidated
                          AND pg_get_constraintdef(c.oid) LIKE '%SCHEDULED%'
                          AND pg_get_constraintdef(c.oid) LIKE '%UNKNOWN%'
                          AND pg_get_constraintdef(c.oid) LIKE '%UNSUPPORTED%'
                          AND pg_get_constraintdef(c.oid) LIKE '%REJECTED%'
                          AND pg_get_constraintdef(c.oid) LIKE '%EXPIRED%')
                      UNION ALL
                      SELECT 'column', 'device_commands.' || expected.name
                      FROM (VALUES ('result_payload'), ('completion_session_id'), ('completion_device_revision'),
                        ('completion_dispatch_attempts'), ('completion_next_attempt_utc')) AS expected(name)
                      WHERE NOT EXISTS (SELECT 1 FROM information_schema.columns c WHERE c.table_schema=current_schema()
                        AND c.table_name='device_commands' AND c.column_name=expected.name)
                    ) missing ORDER BY kind,name LIMIT 1
                    """;
                var missing = await command.ExecuteScalarAsync(ct);
                return missing is null or DBNull
                    ? new(true, "Database schema is compatible.")
                    : new(false, $"Required schema object {missing} is missing. Back up and rehearse the approved upgrade before starting the server.");
            }
            finally { await db.Database.CloseConnectionAsync(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            logger.LogError("Database schema compatibility verification failed ({ErrorType}); inspect database connectivity and migration state.", ex.GetType().Name);
            return new(false, "Database schema compatibility could not be verified. Check database access, migration history and schema before starting the server.");
        }
    }

    internal static string PendingMigrationMessage(string? database, IReadOnlyCollection<string> pending)
    {
        string safeDatabase;
        try { safeDatabase = DatabaseTargetGuard.ValidateTargetDatabaseName(database, allowSourceDatabase: true); }
        catch (InvalidOperationException) { safeDatabase = "<unavailable>"; }
        return $"Database schema validation failed.\nDatabase: {safeDatabase}\nPending migrations:\n" +
            string.Join("\n", pending.Select(id => $"- {id}")) +
            "\nBack up the database, review and rehearse the migration script, then apply the approved upgrade and restart.";
    }
}

/// <summary>Runs before business background services and prevents incompatible startup.</summary>
public sealed class DatabaseSchemaStartupGuard(IServiceScopeFactory scopes) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<DatabaseSchemaCompatibility>().CheckAsync(cancellationToken);
        if (!result.Compatible) throw new InvalidOperationException(result.Message);
    }
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
