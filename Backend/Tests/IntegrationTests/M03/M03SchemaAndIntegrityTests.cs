using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using FluentAssertions;
using GamingCafe.Api.Data;
using GamingCafe.Api.Models;
using GamingCafe.Api.Services;
using GamingCafe.Shared.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace GamingCafe.IntegrationTests.M03;

[Collection(M03Collection.Name)]
public sealed class M03SchemaAndIntegrityTests
{
    private readonly M03Database _fx;
    private readonly ITestOutputHelper _out;
    public M03SchemaAndIntegrityTests(M03Database fx, ITestOutputHelper output) { _fx = fx; _out = output; }

    private async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map)
    {
        await using var conn = new NpgsqlConnection(_fx.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await r.ReadAsync()) list.Add(map(r));
        return list;
    }

    /// <summary>Executes SQL in a transaction that is always rolled back; returns the PostgreSQL error, if any.</summary>
    private async Task<PostgresException?> TryExecuteAsync(string sql)
    {
        await using var conn = new NpgsqlConnection(_fx.ConnectionString);
        await conn.OpenAsync();
        await using var tx = await conn.BeginTransactionAsync();
        try { await new NpgsqlCommand(sql, conn, tx).ExecuteNonQueryAsync(); return null; }
        catch (PostgresException ex) { return ex; }
        finally { if (tx.Connection != null) await tx.RollbackAsync(); }
    }

    // ---------------- Phase 2: migrations and schema ----------------

    [M03Fact]
    public async Task Migrations_AllApplied_InOrder_WithNothingPending()
    {
        await using var db = _fx.CreateContext();
        var defined = db.Database.GetMigrations().ToList();
        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        _out.WriteLine($"Defined migrations: {string.Join(", ", defined)}");
        _out.WriteLine($"Applied migrations (__EFMigrationsHistory): {string.Join(", ", applied)}");

        // Deliberately spelled out: renaming, removing or re-ordering an applied migration must fail here.
        // (20261208102000_MembershipAndWalletsFoundation is compiled out unless EnableExperimentalMembership=true.)
        defined.Should().Equal(
            "20261202120000_InitialPostgreSqlSchema",
            "20261203120000_BranchFoundation",
            "20261203120000_PricingSnapshotAndQuotes",
            "20261203121000_StationFoundation",
            "20261203122000_EnrollmentRevision",
            "20261203170000_K01LayoutsAndTelemetry",
            "20261203202951_BusinessModulesAndArenaActions",
            "20261204190000_CommandLifecycle",
            "20261204200000_CommandObservation",
            "20261206160000_SessionRevision",
            "20261206170000_DeviceSessionRevision",
            "20261206180000_SessionTransferEvent",
            "20261207120000_SessionOperationIdempotency",
            "20261207130000_DurableSessionCompletionLock",
            "20261207140000_SessionInvoiceFinalization",
            "20261208100000_AuthRefreshAndBranchScope",
            "20261208100000_SessionEventTypesUnion",
            "20261208101000_BranchScopeBusinessModules",
            "20261208120000_SessionFinalInvoices",
            "20261209100000_ApprovedGameLaunchCatalog",
            "20261209110000_GameCatalogArtwork",
            "20261209140000_UserNotificationsAndCustomerWallets",
            "20261209180000_HumanSecurityRevision",
            "20261210120000_ReferentialIntegrityFollowUp",
            "20261213120000_BookingOccupancyProtection",
            "20261213140010_CustomerPortalAndDeviceEnrollment",
            "20261213181133_SessionActivationRecovery",
            "20261213190238_CustomerSelfServiceExtensions",
            "20261214051748_FoodOrderingAndPhotos",
            "20261215090000_RemoteCommandTypes");
        applied.Should().Equal(defined, "history must list every migration in timestamp order");
        (await db.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
    }

    [M03Fact]
    public async Task EfModel_MatchesMigratedSchema_TablesColumnsTypesNullabilityKeys()
    {
        var columns = await QueryAsync(
            "SELECT table_name, column_name, is_nullable, data_type, udt_name, character_maximum_length, numeric_precision, numeric_scale, column_default " +
            "FROM information_schema.columns WHERE table_schema='public'",
            r => new
            {
                Table = r.GetString(0), Column = r.GetString(1), Nullable = r.GetString(2) == "YES", DataType = r.GetString(3), Udt = r.GetString(4),
                MaxLen = r.IsDBNull(5) ? (int?)null : r.GetInt32(5), Precision = r.IsDBNull(6) ? (int?)null : r.GetInt32(6),
                Scale = r.IsDBNull(7) ? (int?)null : r.GetInt32(7), HasDefault = !r.IsDBNull(8)
            });
        var byKey = columns.ToDictionary(c => (c.Table, c.Column));
        // Tables with a BEFORE INSERT trigger: they may fill a column the application leaves null.
        var beforeInsertTriggerTables = (await QueryAsync(
            "SELECT DISTINCT c.relname FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid " +
            "WHERE NOT t.tgisinternal AND (t.tgtype & 2) = 2 AND (t.tgtype & 4) = 4 AND c.relnamespace = 'public'::regnamespace",
            r => r.GetString(0))).ToHashSet();
        var dbFks = await QueryAsync(
            "SELECT c.conrelid::regclass::text, (SELECT string_agg(a.attname, ',' ORDER BY k.ord) FROM unnest(c.conkey) WITH ORDINALITY k(attnum, ord) " +
            "JOIN pg_attribute a ON a.attrelid=c.conrelid AND a.attnum=k.attnum), c.confrelid::regclass::text FROM pg_constraint c WHERE c.contype='f' AND c.connamespace='public'::regnamespace",
            r => (Table: r.GetString(0), Columns: r.GetString(1), Principal: r.GetString(2)));

        await using var db = _fx.CreateContext();
        var errors = new List<string>();
        var warnings = new List<string>();
        int checkedColumns = 0, checkedFks = 0;
        foreach (var entity in db.Model.GetEntityTypes())
        {
            var table = entity.GetTableName() ?? entity.GetViewName();
            var store = entity.GetTableName() != null ? StoreObjectIdentifier.Table(table!, entity.GetSchema()) : StoreObjectIdentifier.View(table!, entity.GetViewSchema());
            foreach (var p in entity.GetProperties())
            {
                var col = p.GetColumnName(store)!;
                checkedColumns++;
                if (!byKey.TryGetValue((table!, col), out var c)) { errors.Add($"MISSING COLUMN {table}.{col} ({entity.ClrType.Name}.{p.Name})"); continue; }
                var clr = Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType;
                if (clr == typeof(DateTime) && c.Udt != "timestamptz") errors.Add($"TYPE {table}.{col}: DateTime mapped to {c.Udt}, expected timestamptz");
                if (clr == typeof(decimal))
                {
                    if (c.Udt != "numeric") errors.Add($"TYPE {table}.{col}: decimal mapped to {c.Udt}");
                    else if (p.GetPrecision() != c.Precision || p.GetScale() != c.Scale)
                        errors.Add($"PRECISION {table}.{col}: model ({p.GetPrecision()},{p.GetScale()}) vs database ({c.Precision},{c.Scale})");
                }
                if (p.GetMaxLength() is int ml && c.MaxLen is int dl && ml != dl) errors.Add($"LENGTH {table}.{col}: model {ml} vs database {dl}");
                if (entity.GetTableName() != null)
                {
                    // A property declared ValueGeneratedOnAdd is populated by the store when the application leaves it null; for a
                    // NOT NULL column with no default that only works if a BEFORE INSERT trigger on the table does it
                    // (gaming_sessions.station_id, filled by trg_gaming_sessions_resolve_station).
                    var storeGeneratedByTrigger = p.ValueGenerated == ValueGenerated.OnAdd && beforeInsertTriggerTables.Contains(table!);
                    if (p.IsNullable && !c.Nullable && !c.HasDefault && !p.IsKey() && !storeGeneratedByTrigger)
                        errors.Add($"NULLABILITY {table}.{col}: model allows NULL but database is NOT NULL without default");
                    else if (!p.IsNullable && c.Nullable && !p.IsKey())
                        warnings.Add($"nullability {table}.{col}: model NOT NULL, database allows NULL (stricter model, not a runtime fault)");
                }
            }
            if (entity.GetTableName() == null) continue; // keyless/view mappings have no DB constraints
            foreach (var fk in entity.GetForeignKeys())
            {
                if (fk.PrincipalEntityType.GetTableName() == null) continue;
                checkedFks++;
                var cols = string.Join(",", fk.Properties.Select(p => p.GetColumnName(store)));
                var principal = fk.PrincipalEntityType.GetTableName();
                if (dbFks.Any(d => d.Table == table && d.Columns == cols && d.Principal == principal)) continue;
                // Documented, deliberate difference: the migration enforces the two single-column model FKs of
                // session_extension_requests with ONE stricter composite FK (session_id, device_id) -> gaming_sessions(id, device_id),
                // which also guarantees the device matches the session (devices are reached through gaming_sessions.device_id).
                if (table == "session_extension_requests" && cols is "session_id" or "device_id" &&
                    dbFks.Any(d => d.Table == table && d.Columns == "session_id,device_id" && d.Principal == "gaming_sessions"))
                {
                    warnings.Add($"fk {table}({cols}) -> {principal}: enforced by composite FK (session_id,device_id) -> gaming_sessions(id,device_id)");
                    continue;
                }
                errors.Add($"MISSING FK {table}({cols}) -> {principal}");
            }
        }
        foreach (var w in warnings) _out.WriteLine("WARN  " + w);
        foreach (var e in errors) _out.WriteLine("ERROR " + e);
        _out.WriteLine($"Entity types: {db.Model.GetEntityTypes().Count()}, columns checked: {checkedColumns}, model FKs checked: {checkedFks}, database FKs: {dbFks.Count}, errors: {errors.Count}, warnings: {warnings.Count}");
        errors.Should().BeEmpty();
    }

    // ---------------- Phase 4: foreign keys ----------------

    [M03Fact]
    public async Task ReferentialIntegrityFollowUp_ConstraintsExist_AreValidated_AndUseTheDocumentedDeleteRules()
    {
        // pg_constraint.confdeltype: a = no action, r = restrict, c = cascade, n = set null
        var expected = new (string Table, string Column, string Parent, string DeleteRule)[]
        {
            ("session_invoice_finalizations", "actor_user_id", "users", "r"),
            ("session_final_invoices", "finalized_by_user_id", "users", "r"),
            ("maintenance_audit_events", "device_id", "devices", "c"),
            ("tournaments", "winner_participant_id", "tournament_participants", "n"),
            ("pos_stock_movements", "reference_id", "pos_orders", "r"),
        };
        var actual = await QueryAsync(
            "SELECT c.conrelid::regclass::text, a.attname, c.confrelid::regclass::text, c.confdeltype::text, c.convalidated " +
            "FROM pg_constraint c JOIN pg_attribute a ON a.attrelid = c.conrelid AND a.attnum = ANY(c.conkey) " +
            "WHERE c.contype = 'f' AND array_length(c.conkey, 1) = 1",
            r => (Table: r.GetString(0), Column: r.GetString(1), Parent: r.GetString(2), Rule: r.GetString(3), Validated: r.GetBoolean(4)));
        foreach (var (table, column, parent, rule) in expected)
        {
            var match = actual.Where(a => a.Table == table && a.Column == column).ToList();
            match.Should().ContainSingle($"{table}.{column} must have exactly one foreign key");
            match[0].Parent.Should().Be(parent, $"{table}.{column}");
            match[0].Rule.Should().Be(rule, $"{table}.{column} delete rule");
            match[0].Validated.Should().BeTrue($"{table}.{column} must be validated, not NOT VALID");
        }
    }

    [M03Fact]
    public async Task ForeignKeys_EveryReferenceColumnIsConstrained_AndInvalidReferencesAreRejected()
    {
        // Every uuid column named *_id (other than documented polymorphic/correlation ids) must carry a FK.
        var unconstrained = await QueryAsync(
            "SELECT c.table_name||'.'||c.column_name FROM information_schema.columns c JOIN information_schema.tables t USING (table_schema, table_name) " +
            "WHERE c.table_schema='public' AND t.table_type='BASE TABLE' AND c.udt_name='uuid' AND c.column_name LIKE '%\\_id' ESCAPE '\\' " +
            "AND NOT EXISTS (SELECT 1 FROM pg_constraint k JOIN pg_attribute a ON a.attrelid=k.conrelid AND a.attnum = ANY(k.conkey) " +
            "  WHERE k.contype='f' AND k.conrelid=(quote_ident(c.table_name))::regclass AND a.attname=c.column_name) ORDER BY 1",
            r => r.GetString(0));
        _out.WriteLine("uuid *_id columns without FK: " + string.Join(", ", unconstrained));
        // Every uuid *_id column without a foreign key is listed here WITH the reason there is no parent table to point at.
        // Anything that does have a parent table must carry a real constraint instead (see ReferentialIntegrityFollowUp).
        var intentionallyUnconstrained = new Dictionary<string, string>
        {
            ["agent_logs.correlation_id"] = "correlation id supplied by the Agent; groups log lines, identifies no row",
            ["agent_logs.event_id"] = "event id generated by the Agent; identifies the event, not a row elsewhere",
            ["audit_logs.target_id"] = "polymorphic: points at a row of whichever table target_type names",
            ["maintenance_audit_events.event_id"] = "event id generated by the device; half of the (device_id, event_id) idempotency key",
            ["session_invoice_finalizations.correlation_id"] = "id of the lock command queued by the same completion (device_commands.id); correlation only, so retention of old commands stays independent of the finalization ledger",
            ["session_operations.caller_id"] = "idempotency scope taken from the JWT subject; replay protection must not depend on the user row still existing",
            ["staff_refresh_tokens.family_id"] = "random id shared by one chain of rotated refresh tokens; no family table exists",
            ["user_notifications.entity_id"] = "polymorphic: the row of whichever table entity_type names"
        };
        unconstrained.Should().BeEquivalentTo(intentionallyUnconstrained.Keys,
            "only correlation ids, event ids, polymorphic references and idempotency scopes may be unconstrained; a column with a parent table needs a foreign key");

        var device = await _fx.CreateApprovedDeviceAsync("FK");
        var (sessionId, invoiceId, _) = await _fx.StartSessionAsync(device);
        var otherDevice = await _fx.CreateApprovedDeviceAsync("FK2");
        var missing = Guid.NewGuid();
        var cases = new (string Name, string Sql)[]
        {
            // gaming_sessions.device_id is exercised separately below: the station trigger answers first.
            ("gaming_sessions.customer_id", $"INSERT INTO gaming_sessions (device_id, customer_id, customer_name, applied_rate_name, applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, session_status) VALUES ('{otherDevice}','{missing}','x','r',1,60,18,'COMPLETED')"),
            ("gaming_sessions.quote_id", $"INSERT INTO gaming_sessions (device_id, quote_id, customer_name, applied_rate_name, applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, session_status) VALUES ('{otherDevice}','{missing}','x','r',1,60,18,'COMPLETED')"),
            ("session_invoices.session_id", $"INSERT INTO session_invoices (session_id, invoice_number, subtotal, total_amount) VALUES ('{missing}','INV-FK-{missing:N}',1,1)"),
            ("session_payments.invoice_id", $"INSERT INTO session_payments (invoice_id, session_id, amount, idempotency_key) VALUES ('{missing}','{sessionId}',1,'fk-{missing:N}')"),
            ("session_payments.session_id", $"INSERT INTO session_payments (invoice_id, session_id, amount, idempotency_key) VALUES ('{invoiceId}','{missing}',1,'fk2-{missing:N}')"),
            ("session_payments.recorded_by_user_id", $"INSERT INTO session_payments (invoice_id, session_id, amount, idempotency_key, recorded_by_user_id) VALUES ('{invoiceId}','{sessionId}',1,'fk3-{missing:N}','{missing}')"),
            ("session_events.session_id", $"INSERT INTO session_events (session_id, device_id, event_type) VALUES ('{missing}','{device}','SESSION_CREATED')"),
            ("session_extension_requests(session_id,device_id) composite", $"INSERT INTO session_extension_requests (session_id, device_id, requested_duration_minutes) VALUES ('{sessionId}','{otherDevice}',15)"),
            ("pricing_quotes.consumed_by_session_id", $"INSERT INTO pricing_quotes (quote_status, pricing_type, duration_minutes, applied_rate_name, applied_hourly_rate, rate_type_applied, minimum_charge_applied, base_amount, discount_amount, tax_percent, tax_method, tax_amount, total_amount, currency, rounding_rule, customer_type, calculated_at_utc, expires_at_utc, consumed_by_session_id, consumed_at_utc) VALUES ('CONSUMED','HOURLY',60,'r',1,'STANDARD',false,1,0,18,'INCLUSIVE',0,1,'INR','R','GUEST',now(),now(),'{missing}',now())"),
            ("device_commands.requested_by", $"INSERT INTO device_commands (device_id, requested_by, command_type, expires_at) VALUES ('{device}','{missing}','LOCK', now() + interval '5 minutes')"),
            ("user_roles.role_id", $"INSERT INTO user_roles (user_id, role_id) VALUES ('{M03Database.AdminUserId}','{missing}')"),
            ("maintenance_audit_events.device_id", $"INSERT INTO maintenance_audit_events (device_id, event_id, event_type, occurred_at, payload) VALUES ('{missing}', gen_random_uuid(), 'ENTER', now(), '{{}}')"),
            ("DELETE devices with sessions (ON DELETE RESTRICT)", $"DELETE FROM devices WHERE id='{device}'"),
            ("DELETE gaming_sessions with invoices (ON DELETE RESTRICT)", $"DELETE FROM gaming_sessions WHERE id='{sessionId}'"),
        };
        // trg_gaming_sessions_resolve_station runs BEFORE INSERT and resolves the device's station, so a session for a device that
        // does not exist is refused by the trigger (check_violation) before any foreign key is evaluated. Both layers are asserted:
        // the trigger's refusal, and the foreign key behind it once the trigger is out of the way (rolled back with the transaction).
        const string sessionColumns = "customer_name, applied_rate_name, applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot";
        var viaTrigger = await TryExecuteAsync($"INSERT INTO gaming_sessions (device_id, {sessionColumns}) VALUES ('{missing}','x','r',1,60,18)");
        viaTrigger.Should().NotBeNull("a session for a missing device must be rejected");
        viaTrigger!.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        viaTrigger.ConstraintName.Should().Be("ck_gaming_sessions_current_station");
        var viaForeignKey = await TryExecuteAsync(
            "ALTER TABLE gaming_sessions DISABLE TRIGGER trg_gaming_sessions_resolve_station; " +
            $"INSERT INTO gaming_sessions (device_id, station_id, {sessionColumns}) VALUES ('{missing}', (SELECT id FROM stations ORDER BY id LIMIT 1), 'x','r',1,60,18)");
        viaForeignKey.Should().NotBeNull("the foreign key on gaming_sessions.device_id must hold without the trigger");
        viaForeignKey!.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);

        foreach (var (name, sql) in cases)
        {
            var ex = await TryExecuteAsync(sql);
            _out.WriteLine($"{name,-62} -> {(ex == null ? "ACCEPTED" : $"REJECTED {ex.SqlState} {ex.ConstraintName}")}");
            ex.Should().NotBeNull($"{name} must be rejected");
            // PostgreSQL reports ON DELETE RESTRICT as restrict_violation (23001); NO ACTION and inserts as foreign_key_violation (23503).
            var expected = name.StartsWith("DELETE", StringComparison.Ordinal) ? PostgresErrorCodes.RestrictViolation : PostgresErrorCodes.ForeignKeyViolation;
            ex!.SqlState.Should().Be(expected, name);
        }

        // Through EF Core as well: the application surfaces the violation as DbUpdateException.
        await using var db = _fx.CreateContext();
        db.SessionEvents.Add(new SessionEvent { SessionId = missing, DeviceId = device, EventType = "SESSION_CREATED", ActorType = "SYSTEM" });
        var efError = await FluentActions.Invoking(() => db.SaveChangesAsync()).Should().ThrowAsync<DbUpdateException>();
        ((PostgresException)efError.Which.InnerException!).SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
    }

    // ---------------- Phase 4: unique active session ----------------

    [M03Fact]
    public async Task ActiveSessionRule_OneCreatedActiveOrPausedSessionPerPc_EnforcedByDatabase()
    {
        var idx = await QueryAsync("SELECT indexdef FROM pg_indexes WHERE indexname='uq_single_active_session_per_device'", r => r.GetString(0));
        _out.WriteLine(idx.Single());
        idx.Single().Should().Contain("UNIQUE").And.Contain("(device_id)").And.Contain("CREATED").And.Contain("ACTIVE").And.Contain("PAUSED");

        var device = await _fx.CreateApprovedDeviceAsync("UQ");
        var other = await _fx.CreateApprovedDeviceAsync("UQ2");
        string Insert(Guid dev, string status) =>
            $"INSERT INTO gaming_sessions (device_id, customer_name, applied_rate_name, applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot, session_status) VALUES ('{dev}','x','r',60,60,18,'{status}');";

        foreach (var first in new[] { "CREATED", "ACTIVE", "PAUSED" })
            foreach (var second in new[] { "CREATED", "ACTIVE", "PAUSED" })
            {
                var ex = await TryExecuteAsync(Insert(device, first) + Insert(device, second));
                _out.WriteLine($"{first} + {second} on same PC -> {ex?.SqlState} {ex?.ConstraintName}");
                ex.Should().NotBeNull();
                ex!.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
                ex.ConstraintName.Should().Be("uq_single_active_session_per_device");
            }
        (await TryExecuteAsync(Insert(device, "ACTIVE") + Insert(other, "ACTIVE"))).Should().BeNull("different PCs are independent");
        (await TryExecuteAsync(Insert(device, "COMPLETED") + Insert(device, "CANCELLED") + Insert(device, "TERMINATED") + Insert(device, "ACTIVE")))
            .Should().BeNull("finished sessions do not block a new active session");

        // Service level: second StartSession on the same PC is refused with a business error.
        await _fx.StartSessionAsync(device);
        await FluentActions.Invoking(() => _fx.StartSessionAsync(device)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*already has an active*");
        await using var db = _fx.CreateContext();
        (await db.GamingSessions.CountAsync(s => s.DeviceId == device)).Should().Be(1);
    }

    // ---------------- Phase 4: UTC timestamps ----------------

    [M03Fact]
    public async Task Timestamps_AreTimestamptz_StoredAsUtc_AndReadBackAsUtcRegardlessOfSessionTimeZone()
    {
        var nonTz = await QueryAsync("SELECT table_name||'.'||column_name FROM information_schema.columns WHERE table_schema='public' AND data_type IN ('timestamp without time zone','date','time without time zone')", r => r.GetString(0));
        var tzCount = (await QueryAsync("SELECT count(*) FROM information_schema.columns WHERE table_schema='public' AND data_type='timestamp with time zone'", r => r.GetInt64(0))).Single();
        _out.WriteLine($"timestamptz columns: {tzCount}; non-UTC-safe temporal columns: {nonTz.Count}");
        nonTz.Should().BeEmpty();

        var device = await _fx.CreateApprovedDeviceAsync("UTC");
        var before = DateTime.UtcNow;
        var (sessionId, _, _) = await _fx.StartSessionAsync(device);
        var after = DateTime.UtcNow;

        // Read through a connection whose session time zone is NOT UTC.
        var ist = new NpgsqlConnectionStringBuilder(_fx.ConnectionString) { Timezone = "Asia/Kolkata" }.ConnectionString;
        await using var db = _fx.CreateContext(connectionString: ist);
        var s = await db.GamingSessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
        _out.WriteLine($"StartTimeUtc={s.StartTimeUtc:O} Kind={s.StartTimeUtc!.Value.Kind}; EndTimeUtc={s.EndTimeUtc:O}; CreatedAt={s.CreatedAt:O}");
        s.StartTimeUtc!.Value.Kind.Should().Be(DateTimeKind.Utc);
        s.CreatedAt.Kind.Should().Be(DateTimeKind.Utc);
        s.StartTimeUtc.Value.Should().BeOnOrAfter(before.AddMilliseconds(-1)).And.BeOnOrBefore(after.AddMilliseconds(1));
        (s.EndTimeUtc!.Value - s.StartTimeUtc.Value).Should().Be(TimeSpan.FromMinutes(60));

        await using (var conn = new NpgsqlConnection(ist))
        {
            await conn.OpenAsync();
            var row = await new NpgsqlCommand($"SELECT current_setting('TimeZone'), start_time_utc::text, (start_time_utc AT TIME ZONE 'UTC')::text FROM gaming_sessions WHERE id='{sessionId}'", conn).ExecuteReaderAsync();
            await row.ReadAsync();
            _out.WriteLine($"Session TimeZone={row.GetString(0)}; rendered={row.GetString(1)}; UTC wall clock={row.GetString(2)}");
            row.GetString(1).Should().EndWith("+05:30", "PostgreSQL renders the stored instant in the session zone");
            DateTime.Parse(row.GetString(2)).Should().BeCloseTo(DateTime.SpecifyKind(s.StartTimeUtc.Value, DateTimeKind.Unspecified), TimeSpan.FromMilliseconds(1));
        }

        // Npgsql refuses non-UTC DateTime values for timestamptz, so a local time cannot be silently stored.
        await using var write = _fx.CreateContext();
        var tracked = await write.GamingSessions.SingleAsync(x => x.Id == sessionId);
        tracked.Notes = "utc-check";
        tracked.PausedAtUtc = DateTime.SpecifyKind(DateTime.UtcNow, DateTimeKind.Local);
        var err = await FluentActions.Invoking(() => write.SaveChangesAsync()).Should().ThrowAsync<Exception>();
        _out.WriteLine("Writing DateTimeKind.Local -> " + (err.Which.InnerException ?? err.Which).Message);
        M03Database.Chain(err.Which).Should().Contain(e => e is ArgumentException || e is InvalidCastException, "Npgsql must refuse non-UTC DateTime for timestamptz");
    }

    // ---------------- Phase 4: indexes ----------------

    [M03Fact]
    public async Task Indexes_RequiredForSessionPaymentAndQueueQueries_Exist()
    {
        var indexes = (await QueryAsync("SELECT indexname, indexdef FROM pg_indexes WHERE schemaname='public'", r => (Name: r.GetString(0), Def: r.GetString(1))))
            .ToDictionary(x => x.Name, x => x.Def);
        var required = new (string Purpose, Func<string, bool> Match)[]
        {
            ("one active session per PC (partial unique)", d => d.Contains("UNIQUE") && d.Contains("ON public.gaming_sessions") && d.Contains("(device_id) WHERE")),
            ("sessions by device+status", d => d.Contains("ON public.gaming_sessions") && d.Contains("(device_id, session_status)")),
            ("active sessions by end time (timer)", d => d.Contains("ON public.gaming_sessions") && d.Contains("(session_status, end_time_utc)")),
            ("sessions by created_at (history)", d => d.Contains("ON public.gaming_sessions") && d.Contains("(created_at DESC)")),
            ("payment idempotency key (unique)", d => d.Contains("UNIQUE") && d.Contains("ON public.session_payments") && d.Contains("(idempotency_key)")),
            ("payments by invoice", d => d.Contains("ON public.session_payments") && d.Contains("(invoice_id)")),
            ("payments by session", d => d.Contains("ON public.session_payments") && d.Contains("(session_id, created_at DESC)")),
            ("invoices by session", d => d.Contains("ON public.session_invoices") && d.Contains("(session_id)")),
            ("invoice number (unique)", d => d.Contains("UNIQUE") && d.Contains("ON public.session_invoices") && d.Contains("(invoice_number)")),
            ("session timeline", d => d.Contains("ON public.session_events") && d.Contains("(session_id, occurred_at)")),
            ("one pending extension per session", d => d.Contains("UNIQUE") && d.Contains("ON public.session_extension_requests") && d.Contains("WHERE")),
            ("quote consumed once", d => d.Contains("UNIQUE") && d.Contains("ON public.pricing_quotes") && d.Contains("(consumed_by_session_id)")),
            ("one session per quote", d => d.Contains("UNIQUE") && d.Contains("ON public.gaming_sessions") && d.Contains("(quote_id)")),
            ("outbox pending queue", d => d.Contains("ON public.notification_outbox") && d.Contains("(status, next_attempt_at_utc)")),
            ("device code (unique)", d => d.Contains("UNIQUE") && d.Contains("ON public.devices") && d.Contains("(device_code)")),
            ("one default rate (partial unique)", d => d.Contains("UNIQUE") && d.Contains("ON public.session_rates") && d.Contains("WHERE")),
        };
        var missing = new List<string>();
        foreach (var (purpose, match) in required)
        {
            var hit = indexes.FirstOrDefault(kv => match(kv.Value));
            _out.WriteLine($"{purpose,-42} -> {(hit.Key ?? "MISSING")}");
            if (hit.Key == null) missing.Add(purpose);
        }

        // Informational: FK columns without a leading index, and exact-duplicate indexes.
        var unindexedFks = await QueryAsync(
            "SELECT c.conrelid::regclass||'('||a.attname||')' FROM pg_constraint c JOIN pg_attribute a ON a.attrelid=c.conrelid AND a.attnum=c.conkey[1] " +
            "WHERE c.contype='f' AND c.connamespace='public'::regnamespace AND NOT EXISTS (SELECT 1 FROM pg_index i WHERE i.indrelid=c.conrelid AND i.indkey[0]=c.conkey[1]) ORDER BY 1",
            r => r.GetString(0));
        _out.WriteLine($"INFO FK columns without a leading index ({unindexedFks.Count}): {string.Join(", ", unindexedFks)}");
        var duplicates = await QueryAsync(
            "SELECT string_agg(indexrelid::regclass::text, ' = ') FROM pg_index WHERE indrelid::regclass::text NOT LIKE 'pg_%' GROUP BY indrelid, indkey::text, coalesce(indpred::text,''), indexprs::text HAVING count(*) > 1",
            r => r.GetString(0));
        _out.WriteLine($"INFO duplicate indexes ({duplicates.Count}): {string.Join("; ", duplicates)}");
        missing.Should().BeEmpty();
    }

    /// <summary>
    /// Approved catalog: Documentation/Phase21/Phase21-Database-ERD.md section 4. The ERD's session_transactions table
    /// became a view over session_payments (04_business_session_schema.sql), so its indexes are expected on session_payments.
    /// </summary>
    [M03Fact]
    public async Task Indexes_MatchApprovedErdIndexCatalog()
    {
        var defs = await QueryAsync("SELECT indexdef FROM pg_indexes WHERE schemaname='public'", r => r.GetString(0));
        var catalog = new (string ErdName, string Table, string Columns, string? Where)[]
        {
            ("uq_session_rates_default", "session_rates", "(is_default)", "is_default = true"),
            ("idx_session_packages_active", "session_packages", "(is_active, sort_order)", null),
            ("uq_single_active_session_per_device", "gaming_sessions", "(device_id)", "CREATED"),
            ("idx_gaming_sessions_device_status", "gaming_sessions", "(device_id, session_status)", null),
            ("idx_gaming_sessions_status_end_time", "gaming_sessions", "(session_status, end_time_utc)", "ACTIVE"),
            ("idx_gaming_sessions_created_at", "gaming_sessions", "(created_at DESC)", null),
            ("uq_single_pending_extension_per_session", "session_extension_requests", "(session_id)", "PENDING"),
            ("idx_session_extensions_status_time", "session_extension_requests", "(request_status, requested_at DESC)", null),
            ("uq_session_transactions_idempotency", "session_payments", "(idempotency_key)", null),
            ("idx_session_transactions_session", "session_payments", "(session_id, created_at DESC)", null),
            ("idx_session_transactions_status_created", "session_payments", "(payment_status, created_at DESC)", null),
            ("idx_session_events_session_timeline", "session_events", "(session_id, occurred_at)", null),
            ("idx_session_events_device_time", "session_events", "(device_id, occurred_at DESC)", null),
        };
        var missing = new List<string>();
        foreach (var (erd, table, cols, where) in catalog)
        {
            var hit = defs.FirstOrDefault(d => d.Contains($"ON public.{table} ") && d.Contains(cols) && (where == null || d.Contains(where)));
            _out.WriteLine($"{erd,-42} {table}{cols,-40} -> {(hit == null ? "MISSING" : hit[..hit.IndexOf(" ON ", StringComparison.Ordinal)])}");
            if (hit == null) missing.Add($"{erd}: {table}{cols}");
        }
        missing.Should().BeEmpty("every index in the approved ERD catalog must exist");
    }

    // ---------------- Phase 4: financial constraints ----------------

    [M03Fact]
    public async Task FinancialConstraints_RejectInvalidAmounts_PrecisionIsTwoDecimals_AndLedgerIsImmutable()
    {
        var device = await _fx.CreateApprovedDeviceAsync("FIN");
        var (sessionId, invoiceId, total) = await _fx.StartSessionAsync(device);
        string Pay(string type, string amount, string status = "PAID") =>
            $"INSERT INTO session_payments (invoice_id, session_id, payment_type, amount, payment_status, idempotency_key) VALUES ('{invoiceId}','{sessionId}','{type}',{amount},'{status}','fin-{Guid.NewGuid():N}')";
        var rejected = new (string Name, string Sql, string State)[]
        {
            ("payment INITIAL_PAYMENT negative", Pay("INITIAL_PAYMENT", "-1.00"), PostgresErrorCodes.CheckViolation),
            ("payment zero amount", Pay("ADJUSTMENT", "0.00"), PostgresErrorCodes.CheckViolation),
            ("payment REFUND positive", Pay("REFUND", "5.00", "REFUNDED"), PostgresErrorCodes.CheckViolation),
            ("payment unknown type", Pay("BONUS", "5.00"), PostgresErrorCodes.CheckViolation),
            ("payment unknown method", $"INSERT INTO session_payments (invoice_id, session_id, amount, payment_method, idempotency_key) VALUES ('{invoiceId}','{sessionId}',1,'CRYPTO','fin-m-{Guid.NewGuid():N}')", PostgresErrorCodes.CheckViolation),
            ("payment amount overflow > NUMERIC(10,2)", Pay("INITIAL_PAYMENT", "100000000.00"), PostgresErrorCodes.NumericValueOutOfRange),
            ("invoice negative total", $"INSERT INTO session_invoices (session_id, invoice_number, subtotal, total_amount) VALUES ('{sessionId}','INV-NEG-{Guid.NewGuid():N}',1,-1)", PostgresErrorCodes.CheckViolation),
            ("invoice negative tax", $"INSERT INTO session_invoices (session_id, invoice_number, subtotal, total_amount, tax_amount) VALUES ('{sessionId}','INV-NT-{Guid.NewGuid():N}',1,1,-0.01)", PostgresErrorCodes.CheckViolation),
            ("invoice tax % > 100", $"INSERT INTO session_invoices (session_id, invoice_number, subtotal, total_amount, tax_percentage_snapshot) VALUES ('{sessionId}','INV-TP-{Guid.NewGuid():N}',1,1,101)", PostgresErrorCodes.CheckViolation),
            ("duplicate invoice number", $"INSERT INTO session_invoices (session_id, invoice_number, subtotal, total_amount) SELECT session_id, invoice_number, 1, 1 FROM session_invoices WHERE id='{invoiceId}'", PostgresErrorCodes.UniqueViolation),
            ("session discount > base", $"UPDATE gaming_sessions SET discount_amount = base_amount + 1 WHERE id='{sessionId}'", PostgresErrorCodes.CheckViolation),
            ("session negative total", $"UPDATE gaming_sessions SET total_amount = -1 WHERE id='{sessionId}'", PostgresErrorCodes.CheckViolation),
            ("session gst snapshot negative", $"UPDATE gaming_sessions SET gst_percentage_snapshot = -1 WHERE id='{sessionId}'", PostgresErrorCodes.CheckViolation),
            ("session new row without explicit tax rate (no DB default)", $"INSERT INTO gaming_sessions (device_id, customer_name, applied_rate_name, applied_hourly_rate, allocated_duration_minutes, session_status) VALUES ('{device}','x','r',1,60,'COMPLETED')", PostgresErrorCodes.NotNullViolation),
            ("rate negative hourly", "INSERT INTO session_rates (name, hourly_rate) VALUES ('neg', -1)", PostgresErrorCodes.CheckViolation),
            ("rate negative minimum charge", "INSERT INTO session_rates (name, hourly_rate, minimum_charge) VALUES ('neg', 1, -1)", PostgresErrorCodes.CheckViolation),
            ("package negative price", "INSERT INTO session_packages (name, duration_minutes, price) VALUES ('neg', 60, -1)", PostgresErrorCodes.CheckViolation),
            ("quote tax % > 100", "INSERT INTO pricing_quotes (quote_status, pricing_type, duration_minutes, applied_rate_name, applied_hourly_rate, rate_type_applied, minimum_charge_applied, base_amount, discount_amount, tax_percent, tax_method, tax_amount, total_amount, currency, rounding_rule, customer_type, calculated_at_utc, expires_at_utc) VALUES ('ISSUED','HOURLY',60,'r',1,'STANDARD',false,1,0,150,'INCLUSIVE',0,1,'INR','R','GUEST',now(),now())", PostgresErrorCodes.CheckViolation),
        };
        foreach (var (name, sql, state) in rejected)
        {
            var ex = await TryExecuteAsync(sql);
            _out.WriteLine($"{name,-58} -> {(ex == null ? "ACCEPTED" : $"REJECTED {ex.SqlState} {ex.ConstraintName}")}");
            ex.Should().NotBeNull(name);
            ex!.SqlState.Should().Be(state, name);
        }

        // Ledger immutability (append-only trigger).
        await using (var db0 = _fx.CreateContext())
            await new BillingService(db0).ConfirmCashAsync(invoiceId, total, $"fin-pay-{Guid.NewGuid():N}", M03Database.AdminUserId, default);
        foreach (var sql in new[] { $"UPDATE session_payments SET amount = amount + 1 WHERE invoice_id='{invoiceId}'", $"DELETE FROM session_payments WHERE invoice_id='{invoiceId}'" })
        {
            var ex = await TryExecuteAsync(sql);
            _out.WriteLine($"{sql[..30],-58} -> {ex?.SqlState} {ex?.MessageText}");
            ex!.SqlState.Should().Be(PostgresErrorCodes.RaiseException);
        }

        // Precision: PostgreSQL silently ROUNDS a third decimal; the application layer must reject it first.
        var rounded = await QueryAsync("SELECT 10.005::numeric(10,2)::text", r => r.GetString(0));
        _out.WriteLine($"NUMERIC(10,2) cast of 10.005 -> {rounded.Single()} (database rounds; does not reject)");
        await using var db = _fx.CreateContext();
        var billing = new BillingService(db);
        foreach (var bad in new[] { -1m, 0m, 10.005m })
            await FluentActions.Invoking(() => billing.ConfirmCashAsync(invoiceId, bad, $"fin-bad-{Guid.NewGuid():N}", M03Database.AdminUserId, default))
                .Should().ThrowAsync<ArgumentException>($"amount {bad} must be rejected by BillingService");
        var engine = new PricingEngine(new GamingCafe.Api.Repositories.SessionRepository(db), new TaxConfigurationProvider(new GamingCafe.Api.Repositories.SystemSettingsRepository(db)));
        await FluentActions.Invoking(() => engine.CalculateSessionPriceAsync("HOURLY", 60, null, 1.234m)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => engine.CalculateSessionPriceAsync("HOURLY", 60, null, -1m)).Should().ThrowAsync<ArgumentException>();

        // Model precision for every money property is (10,2) and every percentage is (5,2). The only other decimals are the
        // layout canvas coordinates of pc_stations, which are plain numeric (not money) and cannot be retyped in place.
        var notMoney = new HashSet<string> { "PcStation.X", "PcStation.Y", "PcStation.Width", "PcStation.Height" };
        var badPrecision = db.Model.GetEntityTypes().SelectMany(e => e.GetProperties())
            .Where(p => (Nullable.GetUnderlyingType(p.ClrType) ?? p.ClrType) == typeof(decimal))
            .Where(p => !notMoney.Contains($"{p.DeclaringType.ClrType.Name}.{p.Name}"))
            .Where(p => !((p.GetPrecision(), p.GetScale()) is (10, 2) or (5, 2)))
            .Select(p => $"{p.DeclaringType.ClrType.Name}.{p.Name}").ToList();
        badPrecision.Should().BeEmpty();
    }

    [M03Fact]
    public async Task Pricing_UsesAuthoritativeServerValues_AndFailsClosedWithoutTaxConfiguration()
    {
        var device = await _fx.CreateApprovedDeviceAsync("PRICE");
        var (sessionId, invoiceId, _) = await _fx.StartSessionAsync(device, 90);
        await using var db = _fx.CreateContext();
        var s = await db.GamingSessions.AsNoTracking().SingleAsync(x => x.Id == sessionId);
        var inv = await db.SessionInvoices.AsNoTracking().SingleAsync(x => x.Id == invoiceId);
        var rate = await db.SessionRates.AsNoTracking().SingleAsync(r => r.IsDefault && r.IsActive);
        var taxPercent = decimal.Parse((await db.SystemSettings.AsNoTracking().SingleAsync(x => x.SettingKey == BillingSettingKeys.TaxPercent)).SettingValue, System.Globalization.CultureInfo.InvariantCulture);
        var taxMethod = (await db.SystemSettings.AsNoTracking().SingleAsync(x => x.SettingKey == BillingSettingKeys.TaxMethod)).SettingValue.Trim('"');

        new[] { rate.HourlyRate, rate.WeekendRate, rate.PeakRate }.Should().Contain(s.AppliedHourlyRate, "the applied rate comes from the database default rate");
        s.RateId.Should().Be(rate.Id);
        s.BaseAmount.Should().Be(PricingCalculator.HourlyBase(90, s.AppliedHourlyRate));
        var (tax, total) = PricingCalculator.ApplyTax(s.BaseAmount - s.DiscountAmount, taxPercent, taxMethod);
        _out.WriteLine($"rate={s.AppliedHourlyRate} ({s.RateTypeSnapshot}) base={s.BaseAmount} tax%={s.GstPercentageSnapshot} {s.TaxMethodSnapshot} tax={s.TaxAmount} total={s.TotalAmount}; expected tax={tax} total={total}");
        (s.GstPercentageSnapshot, s.TaxMethodSnapshot, s.TaxAmount, s.TotalAmount).Should().Be((taxPercent, taxMethod, tax, total));
        (inv.Subtotal, inv.TaxAmount, inv.TotalAmount, inv.TaxPercentageSnapshot).Should().Be((s.BaseAmount, s.TaxAmount, s.TotalAmount, taxPercent));

        // Remove tax configuration inside a transaction: pricing must refuse, not fall back to a built-in rate.
        await using var tx = await db.Database.BeginTransactionAsync();
        await db.SystemSettings.Where(x => x.SettingKey == BillingSettingKeys.TaxPercent || x.SettingKey == BillingSettingKeys.TaxMethod).ExecuteDeleteAsync();
        var other = await _fx.CreateApprovedDeviceAsync("PRICE2");
        await FluentActions.Invoking(() => M03Database.CreateSessionService(db).StartSessionAsync(new StartSessionRequestDto
            { DeviceId = other, CustomerName = "x", PricingType = "HOURLY", DurationMinutes = 60 }, M03Database.AdminUserId))
            .Should().ThrowAsync<PricingConfigurationException>();
        (await db.GamingSessions.CountAsync(x => x.DeviceId == other)).Should().Be(0);
        await tx.RollbackAsync();
    }

    [M03Fact]
    public async Task FinancialRecords_AreConsistent_AcrossSessionsInvoicesAndPayments()
    {
        // Runs over everything the other M03 tests created in this database (sessions, invoices, payments, refunds).
        var violations = await _fx.FindFinancialViolationsAsync();
        var counts = await QueryAsync("SELECT (SELECT count(*) FROM gaming_sessions), (SELECT count(*) FROM session_invoices), (SELECT count(*) FROM session_payments)", r => $"sessions={r.GetInt64(0)} invoices={r.GetInt64(1)} payments={r.GetInt64(2)}");
        _out.WriteLine(counts.Single());
        foreach (var v in violations) _out.WriteLine("VIOLATION " + v);
        violations.Should().BeEmpty();
    }
}
