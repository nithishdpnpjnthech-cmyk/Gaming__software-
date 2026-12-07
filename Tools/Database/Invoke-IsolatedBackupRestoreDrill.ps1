<#
.SYNOPSIS
    Repeatable, non-destructive PostgreSQL backup and restore drill for the Gaming Cafe database.

.DESCRIPTION
    1. Verifies connectivity, server version and source database information.
    2. Takes a custom-format pg_dump of the SOURCE database, records timings, size and SHA-256,
       and proves the archive is readable with pg_restore --list.
    3. Creates a NEW, EMPTY restore database (it refuses to touch any database that already exists),
       restores the archive into it with pg_restore --exit-on-error and records timings.
    4. Runs the same catalogue / data verification queries against source and restore and reconciles
       them section by section (schema, keys, constraints, indexes, sequences, migration history,
       privileges, row counts, per-table content hashes, financial totals, UTC timestamps).
    5. Optionally runs read-only checks as the application role against the restored database.

    The script never drops, cleans or overwrites a database, never restores into the source database and
    never prints credentials. Supply passwords through the standard libpq mechanisms (pgpass file or the
    PGPASSWORD environment variable set by the operator); nothing is accepted on the command line.

    Use only against an authorised, isolated test cluster. Non-loopback hosts are refused unless
    -AllowNonLoopbackHost is passed after the database owner has approved the target.

.EXAMPLE
    .\Invoke-IsolatedBackupRestoreDrill.ps1 -DbPort 5456 -DbUser drill_admin `
        -SourceDatabase gcms_m03_drill_source -RestoreDatabase gcms_m03_drill_restore `
        -OutputDir C:\Drills\run1 -AppRole gcms_app
#>
[CmdletBinding()]
param(
    [string]$PgBinDir = "",
    [string]$DbHost = "127.0.0.1",
    [Parameter(Mandatory = $true)][int]$DbPort,
    [Parameter(Mandatory = $true)][string]$DbUser,
    [Parameter(Mandatory = $true)][string]$SourceDatabase,
    [Parameter(Mandatory = $true)][string]$RestoreDatabase,
    [Parameter(Mandatory = $true)][string]$OutputDir,
    [string]$AppRole = "",
    [string]$ExpectedMigration = "",
    [switch]$AllowNonLoopbackHost
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# ---------------------------------------------------------------- guards
$namePattern = '^[a-z_][a-z0-9_]{0,62}$'
foreach ($n in @($SourceDatabase, $RestoreDatabase)) {
    if ($n -notmatch $namePattern) { throw "Database names must be lower-case PostgreSQL identifiers: '$n'" }
}
if ($SourceDatabase -eq $RestoreDatabase) { throw "Refusing to run: restore target equals the source database." }
if ($RestoreDatabase -notmatch '(restore|drill)') {
    throw "Refusing to run: the restore database name must contain 'restore' or 'drill' so it can never be an operational database."
}
if (-not $AllowNonLoopbackHost -and @('127.0.0.1', 'localhost', '::1') -notcontains $DbHost) {
    throw "Refusing non-loopback host '$DbHost'. Pass -AllowNonLoopbackHost only for an approved isolated test server."
}
if (-not $PgBinDir) {
    $candidate = Get-ChildItem "C:\Program Files\PostgreSQL\*\bin\pg_dump.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [int]($_.Directory.Parent.Name -replace '\D', '') } -Descending | Select-Object -First 1
    if (-not $candidate) { throw "pg_dump.exe not found. Pass -PgBinDir." }
    $PgBinDir = $candidate.DirectoryName
}
$tools = @{}
foreach ($t in 'psql', 'pg_dump', 'pg_restore', 'pg_dumpall', 'createdb') {
    $p = Join-Path $PgBinDir "$t.exe"
    if (-not (Test-Path $p)) { throw "$t.exe not found in $PgBinDir" }
    $tools[$t] = $p
}

New-Item -ItemType Directory -Force -Path $OutputDir | Out-Null
$OutputDir = (Resolve-Path $OutputDir).Path
$logFile = Join-Path $OutputDir "drill.log"
$results = New-Object System.Collections.Generic.List[object]
$timings = [ordered]@{}

function Write-Log([string]$text) {
    $line = "[{0}] {1}" -f ([DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")), $text
    Add-Content -Path $logFile -Value $line -Encoding UTF8
    Write-Host $line
}
function Add-Result([string]$id, [string]$check, [string]$status, [string]$detail) {
    $results.Add([pscustomobject]@{ Id = $id; Check = $check; Status = $status; Detail = $detail })
    Write-Log ("{0} {1}: {2} - {3}" -f $id, $check, $status, $detail)
}
function ConvertTo-Arg([string]$a) {
    if ($a -notmatch '[\s"]') { return $a }
    return '"' + ($a -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"'
}
function Invoke-Native([string]$exe, [string[]]$arguments, [string]$stdoutFile = "", [string]$stderrFile = "") {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $exe
    $psi.Arguments = ($arguments | ForEach-Object { ConvertTo-Arg $_ }) -join ' '
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $psi.EnvironmentVariables["PGAPPNAME"] = "gcms_backup_restore_drill"
    $psi.EnvironmentVariables["PGCONNECT_TIMEOUT"] = "10"
    $proc = [System.Diagnostics.Process]::Start($psi)
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    $proc.WaitForExit()
    $out = $outTask.Result; $err = $errTask.Result
    if ($stdoutFile) { [IO.File]::WriteAllText($stdoutFile, $out, (New-Object System.Text.UTF8Encoding $false)) }
    if ($stderrFile) { [IO.File]::WriteAllText($stderrFile, $err, (New-Object System.Text.UTF8Encoding $false)) }
    return [pscustomobject]@{ ExitCode = $proc.ExitCode; Out = $out; Err = $err }
}
function Invoke-Psql([string]$db, [string]$sql, [string]$user = $DbUser) {
    $tmp = Join-Path $OutputDir ("_q_{0}.sql" -f [guid]::NewGuid().ToString('N'))
    [IO.File]::WriteAllText($tmp, "SET TIME ZONE 'UTC';`n" + $sql, (New-Object System.Text.UTF8Encoding $false))
    try {
        $r = Invoke-Native $tools.psql @('-X', '-q', '-A', '-t', '-F', '|', '-v', 'ON_ERROR_STOP=1', '-w', '-h', $DbHost, '-p', "$DbPort", '-U', $user, '-d', $db, '-f', $tmp)
    } finally { Remove-Item $tmp -Force -ErrorAction SilentlyContinue }
    if ($r.ExitCode -ne 0) { throw "psql failed on '$db' (exit $($r.ExitCode)): $($r.Err.Trim())" }
    return ($r.Out -replace "`r", '').TrimEnd()
}
function Get-UtcStamp { [DateTime]::UtcNow }
function Format-Stamp([DateTime]$d) { $d.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") }

Write-Log "Drill started. Host=$DbHost Port=$DbPort User=$DbUser Source=$SourceDatabase RestoreTarget=$RestoreDatabase PgBin=$PgBinDir"

# ---------------------------------------------------------------- phase 3: pre-flight and backup
$ver = Invoke-Psql 'postgres' "SELECT version(); SELECT current_setting('server_version_num'); SELECT current_setting('TimeZone'); SELECT inet_server_addr()::text || ':' || inet_server_port();"
Set-Content -Path (Join-Path $OutputDir "01_server_info.txt") -Value $ver -Encoding UTF8
Add-Result "B1" "Database connectivity" "PASS" "Connected to $DbHost`:$DbPort as $DbUser"
$toolVersion = (Invoke-Native $tools.pg_dump @('--version')).Out.Trim()
$serverMajor = [int](($ver -split "`n")[1].Trim()) / 10000
$toolMajor = [int](($toolVersion -replace '^\D+(\d+).*$', '$1'))
if ([math]::Floor($serverMajor) -le $toolMajor) {
    Add-Result "B2" "PostgreSQL version" "PASS" ("Server: {0}; client tools: {1}" -f (($ver -split "`n")[0]).Trim(), $toolVersion)
} else {
    Add-Result "B2" "PostgreSQL version" "FAIL" "pg_dump ($toolVersion) is older than the server; use matching client tools."
}

$existing = Invoke-Psql 'postgres' ("SELECT datname FROM pg_database WHERE datname IN ('{0}','{1}') ORDER BY 1;" -f $SourceDatabase, $RestoreDatabase)
if (($existing -split "`n") -notcontains $SourceDatabase) { throw "Source database '$SourceDatabase' does not exist." }
if (($existing -split "`n") -contains $RestoreDatabase) {
    throw "Restore target '$RestoreDatabase' already exists. This drill never overwrites a database: choose a new name or have the owner drop the old drill database."
}

$sourceInfo = Invoke-Psql $SourceDatabase @"
SELECT 'database', current_database();
SELECT 'oid', oid FROM pg_database WHERE datname = current_database();
SELECT 'owner', pg_get_userbyid(datdba) FROM pg_database WHERE datname = current_database();
SELECT 'encoding', pg_encoding_to_char(encoding) FROM pg_database WHERE datname = current_database();
SELECT 'collate', datcollate FROM pg_database WHERE datname = current_database();
SELECT 'size_bytes', pg_database_size(current_database());
SELECT 'size_pretty', pg_size_pretty(pg_database_size(current_database()));
SELECT 'public_tables', count(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE';
SELECT 'latest_migration', coalesce(max("MigrationId"), '(none)') FROM "__EFMigrationsHistory";
SELECT 'captured_at_utc', to_char(clock_timestamp(), 'YYYY-MM-DD"T"HH24:MI:SS.US"Z"');
"@
Set-Content -Path (Join-Path $OutputDir "02_source_info.txt") -Value $sourceInfo -Encoding UTF8
Add-Result "B3" "Source database information recorded" "PASS" (($sourceInfo -split "`n" | Where-Object { $_ -match '^(size_pretty|public_tables|latest_migration)\|' }) -join '; ')
$sourceSize = [int64](($sourceInfo -split "`n" | Where-Object { $_ -like 'size_bytes|*' }) -replace '^size_bytes\|', '')

$drive = (Get-Item $OutputDir).PSDrive
$freeBytes = [int64]$drive.Free
if ($freeBytes -gt ($sourceSize * 3)) {
    Add-Result "B4" "Free disk space" "PASS" ("{0:N0} bytes free on {1}: (source {2:N0} bytes)" -f $freeBytes, $drive.Name, $sourceSize)
} else {
    Add-Result "B4" "Free disk space" "FAIL" ("Only {0:N0} bytes free for a {1:N0} byte database" -f $freeBytes, $sourceSize)
    throw "Insufficient disk space."
}

$backupDir = Join-Path $OutputDir "backup"
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null
Add-Result "B5" "Dedicated backup directory" "PASS" $backupDir
$stamp = (Get-UtcStamp).ToString("yyyyMMddTHHmmssZ")
$backupFile = Join-Path $backupDir ("{0}_{1}.dump" -f $SourceDatabase, $stamp)

$t0 = Get-UtcStamp
$dump = Invoke-Native $tools.pg_dump @('-w', '-h', $DbHost, '-p', "$DbPort", '-U', $DbUser, '-d', $SourceDatabase, '-F', 'c', '-v', '-f', $backupFile) "" (Join-Path $OutputDir "03_pg_dump.log")
$t1 = Get-UtcStamp
$timings.backup_start_utc = Format-Stamp $t0
$timings.backup_end_utc = Format-Stamp $t1
$timings.backup_seconds = [math]::Round(($t1 - $t0).TotalSeconds, 3)
if ($dump.ExitCode -ne 0 -or -not (Test-Path $backupFile) -or (Get-Item $backupFile).Length -eq 0) {
    Add-Result "B6" "pg_dump custom-format backup" "FAIL" "exit code $($dump.ExitCode); see 03_pg_dump.log"
    throw "Backup failed."
}
$dumpWarnings = @($dump.Err -split "`n" | Where-Object { $_ -match '(?i)warning|error' })
Add-Result "B6" "pg_dump custom-format backup" "PASS" ("exit 0 in {0}s; {1} warning/error lines" -f $timings.backup_seconds, $dumpWarnings.Count)
$size = (Get-Item $backupFile).Length
$timings.backup_size_bytes = $size
$hash = (Get-FileHash -Path $backupFile -Algorithm SHA256).Hash
"$hash  $(Split-Path -Leaf $backupFile)" | Set-Content -Path "$backupFile.sha256" -Encoding ASCII
Add-Result "B7" "Backup file size and SHA-256" "PASS" ("{0:N0} bytes; SHA256 {1}" -f $size, $hash)

$list = Invoke-Native $tools.pg_restore @('--list', $backupFile) (Join-Path $OutputDir "04_pg_restore_list.txt") (Join-Path $OutputDir "04_pg_restore_list.err")
$tocLines = @($list.Out -split "`n" | Where-Object { $_ -match '^\d+;' })
$tocData = @($tocLines | Where-Object { $_ -match ' TABLE DATA ' }).Count
$publicTables = [int](($sourceInfo -split "`n" | Where-Object { $_ -like 'public_tables|*' }) -replace '^public_tables\|', '')
if ($list.ExitCode -eq 0 -and $tocLines.Count -gt 0 -and $tocData -eq $publicTables) {
    Add-Result "B8" "Archive readable (pg_restore --list)" "PASS" ("{0} TOC entries; {1} TABLE DATA entries for {2} tables" -f $tocLines.Count, $tocData, $publicTables)
} else {
    Add-Result "B8" "Archive readable (pg_restore --list)" "FAIL" ("exit {0}; {1} TOC entries; {2} TABLE DATA vs {3} tables" -f $list.ExitCode, $tocLines.Count, $tocData, $publicTables)
}

$globalsFile = Join-Path $backupDir ("cluster_globals_{0}.sql" -f $stamp)
$globals = Invoke-Native $tools.pg_dumpall @('-w', '-h', $DbHost, '-p', "$DbPort", '-U', $DbUser, '--globals-only', '--no-role-passwords', '-f', $globalsFile) "" (Join-Path $OutputDir "05_pg_dumpall_globals.log")
if ($globals.ExitCode -eq 0) {
    Add-Result "B9" "Cluster roles exported (no passwords)" "PASS" (Split-Path -Leaf $globalsFile)
} else {
    Add-Result "B9" "Cluster roles exported (no passwords)" "FAIL" "exit $($globals.ExitCode)"
}

# ---------------------------------------------------------------- phase 4: restore into a NEW database
$enc = ($sourceInfo -split "`n" | Where-Object { $_ -like 'encoding|*' }) -replace '^encoding\|', ''
$t2 = Get-UtcStamp
$timings.restore_start_utc = Format-Stamp $t2
$create = Invoke-Native $tools.createdb @('-w', '-h', $DbHost, '-p', "$DbPort", '-U', $DbUser, '-T', 'template0', '-E', $enc, $RestoreDatabase)
if ($create.ExitCode -ne 0) { throw "createdb failed: $($create.Err.Trim())" }
$iso = Invoke-Psql $RestoreDatabase @"
SELECT current_database();
SELECT count(*) FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema');
SELECT (SELECT oid FROM pg_database WHERE datname = current_database()) <> (SELECT oid FROM pg_database WHERE datname = '$SourceDatabase');
"@
$isoLines = $iso -split "`n"
if ($isoLines[0] -eq $RestoreDatabase -and $isoLines[1] -eq '0' -and $isoLines[2] -eq 't') {
    Add-Result "R1" "Restore target is a new, empty, separate database" "PASS" "$RestoreDatabase created from template0 ($enc); 0 user tables; different OID from $SourceDatabase"
} else {
    Add-Result "R1" "Restore target is a new, empty, separate database" "FAIL" ($isoLines -join ' / ')
    throw "Restore target isolation check failed."
}

$restore = Invoke-Native $tools.pg_restore @('-w', '-h', $DbHost, '-p', "$DbPort", '-U', $DbUser, '-d', $RestoreDatabase, '--exit-on-error', '-v', $backupFile) "" (Join-Path $OutputDir "06_pg_restore.log")
$t3 = Get-UtcStamp
$timings.restore_end_utc = Format-Stamp $t3
$timings.restore_seconds = [math]::Round(($t3 - $t2).TotalSeconds, 3)
$restoreErrors = @($restore.Err -split "`n" | Where-Object { $_ -match '(?i)^pg_restore: (error|warning)' })
if ($restore.ExitCode -eq 0 -and $restoreErrors.Count -eq 0) {
    Add-Result "R2" "pg_restore into isolated database" "PASS" ("exit 0 in {0}s; 0 error/warning lines" -f $timings.restore_seconds)
} else {
    Add-Result "R2" "pg_restore into isolated database" "FAIL" ("exit {0}; {1} error/warning lines; see 06_pg_restore.log" -f $restore.ExitCode, $restoreErrors.Count)
}
$conn = Invoke-Psql $RestoreDatabase "SELECT current_database() || ' accepts connections; server time ' || to_char(now(),'YYYY-MM-DD HH24:MI:SS TZ');"
Add-Result "R3" "Restored database connectivity" "PASS" $conn

# ---------------------------------------------------------------- phase 5: identical verification queries on both sides
$verificationSql = @'
\echo '## schemas'
SELECT nspname FROM pg_namespace WHERE nspname NOT LIKE 'pg\_%' AND nspname <> 'information_schema' ORDER BY 1;
\echo '## extensions'
SELECT extname, extversion FROM pg_extension ORDER BY 1;
\echo '## tables'
SELECT table_schema, table_name, table_type FROM information_schema.tables WHERE table_schema NOT IN ('pg_catalog','information_schema') ORDER BY 1,2;
\echo '## columns'
SELECT table_name, ordinal_position, column_name, data_type, coalesce(character_maximum_length::text,''), coalesce(numeric_precision::text,''), coalesce(numeric_scale::text,''), is_nullable, coalesce(column_default,'') FROM information_schema.columns WHERE table_schema = 'public' ORDER BY 1,2;
\echo '## primary_keys'
SELECT conrelid::regclass::text, conname, pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'p' AND connamespace = 'public'::regnamespace ORDER BY 1,2;
\echo '## unique_constraints'
SELECT conrelid::regclass::text, conname, pg_get_constraintdef(oid) FROM pg_constraint WHERE contype = 'u' AND connamespace = 'public'::regnamespace ORDER BY 1,2;
\echo '## foreign_keys'
SELECT conrelid::regclass::text, conname, pg_get_constraintdef(oid), convalidated FROM pg_constraint WHERE contype = 'f' AND connamespace = 'public'::regnamespace ORDER BY 1,2;
\echo '## check_constraints'
SELECT conrelid::regclass::text, conname, pg_get_constraintdef(oid), convalidated FROM pg_constraint WHERE contype = 'c' AND connamespace = 'public'::regnamespace ORDER BY 1,2;
\echo '## indexes'
SELECT tablename, indexname, indexdef FROM pg_indexes WHERE schemaname = 'public' ORDER BY 1,2;
\echo '## invalid_indexes'
SELECT count(*) FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid WHERE c.relnamespace = 'public'::regnamespace AND NOT (i.indisvalid AND i.indisready);
\echo '## sequences'
SELECT schemaname, sequencename, data_type, start_value, increment_by, coalesce(last_value::text,'(not called)') FROM pg_sequences WHERE schemaname = 'public' ORDER BY 1,2;
\echo '## triggers'
SELECT tgrelid::regclass::text, tgname, pg_get_triggerdef(oid), tgenabled FROM pg_trigger WHERE NOT tgisinternal ORDER BY 1,2;
\echo '## views'
SELECT viewname, md5(definition) FROM pg_views WHERE schemaname = 'public' ORDER BY 1;
\echo '## functions'
SELECT p.proname, pg_get_function_identity_arguments(p.oid), md5(pg_get_functiondef(p.oid)) FROM pg_proc p WHERE p.pronamespace = 'public'::regnamespace ORDER BY 1,2;
\echo '## table_owners_and_acl'
SELECT c.relname, c.relkind, pg_get_userbyid(c.relowner), coalesce(c.relacl::text,'') FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('r','v','S') ORDER BY 1;
\echo '## migration_history'
SELECT "MigrationId", "ProductVersion" FROM "__EFMigrationsHistory" ORDER BY 1;
\echo '## row_counts'
SELECT table_name, (xpath('/row/c/text()', query_to_xml(format('SELECT count(*) AS c FROM %I.%I', table_schema, table_name), false, true, '')))[1]::text FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' ORDER BY 1;
\echo '## content_hashes'
SELECT table_name, (xpath('/row/c/text()', query_to_xml(format('SELECT md5(coalesce(string_agg(t::text, %L ORDER BY t::text), %L)) AS c FROM %I.%I t', E'\n', '', table_schema, table_name), false, true, '')))[1]::text FROM information_schema.tables WHERE table_schema = 'public' AND table_type = 'BASE TABLE' ORDER BY 1;
\echo '## customers'
SELECT count(*), count(DISTINCT customer_code), sum(CASE WHEN is_active THEN 1 ELSE 0 END), min(created_at_utc), max(created_at_utc) FROM customers;
\echo '## gaming_pcs'
SELECT d.registration_status, count(*), count(s.device_id), min(d.created_at), max(d.updated_at) FROM devices d LEFT JOIN device_status s ON s.device_id = d.id GROUP BY 1 ORDER BY 1;
\echo '## sessions'
SELECT session_status, payment_status, count(*), sum(base_amount), sum(discount_amount), sum(tax_amount), sum(total_amount), min(start_time_utc), max(start_time_utc) FROM gaming_sessions GROUP BY 1,2 ORDER BY 1,2;
\echo '## invoices'
SELECT invoice_status, currency, count(*), sum(subtotal), sum(discount_amount), sum(tax_amount), sum(total_amount) FROM session_invoices GROUP BY 1,2 ORDER BY 1,2;
\echo '## payments'
SELECT payment_type, payment_method, payment_status, count(*), sum(amount), min(amount), max(amount), min(paid_at), max(paid_at) FROM session_payments GROUP BY 1,2,3 ORDER BY 1,2,3;
\echo '## payment_net_by_invoice_hash'
SELECT md5(coalesce(string_agg(invoice_id::text || '=' || net::text, ',' ORDER BY invoice_id), '')) FROM (SELECT invoice_id, sum(amount) AS net FROM session_payments GROUP BY 1) x;
\echo '## pricing_configuration'
SELECT 'rate', id::text, name, hourly_rate::text, coalesce(weekend_rate::text,''), coalesce(peak_rate::text,''), coalesce(minimum_charge::text,''), is_active::text, is_default::text FROM session_rates
UNION ALL SELECT 'package', id::text, name, price::text, duration_minutes::text, '', '', is_active::text, sort_order::text FROM session_packages
UNION ALL SELECT 'setting', setting_key, setting_value::text, '', '', '', '', '', '' FROM system_settings
ORDER BY 1,2;
\echo '## decimal_precision'
SELECT 'session_payments.amount', max(scale(amount)), min(amount)::text, max(amount)::text FROM session_payments
UNION ALL SELECT 'gaming_sessions.total_amount', max(scale(total_amount)), min(total_amount)::text, max(total_amount)::text FROM gaming_sessions
UNION ALL SELECT 'session_invoices.total_amount', max(scale(total_amount)), min(total_amount)::text, max(total_amount)::text FROM session_invoices
UNION ALL SELECT 'session_rates.hourly_rate', max(scale(hourly_rate)), min(hourly_rate)::text, max(hourly_rate)::text FROM session_rates
ORDER BY 1;
\echo '## timestamp_column_types'
SELECT data_type, count(*) FROM information_schema.columns WHERE table_schema = 'public' AND data_type LIKE 'timestamp%' GROUP BY 1 ORDER BY 1;
\echo '## utc_timestamps'
SELECT 'customers.created_at_utc', min(created_at_utc), max(created_at_utc) FROM customers
UNION ALL SELECT 'gaming_sessions.start_time_utc', min(start_time_utc), max(start_time_utc) FROM gaming_sessions
UNION ALL SELECT 'gaming_sessions.actual_end_time_utc', min(actual_end_time_utc), max(actual_end_time_utc) FROM gaming_sessions
UNION ALL SELECT 'session_payments.paid_at', min(paid_at), max(paid_at) FROM session_payments
UNION ALL SELECT 'session_events.occurred_at', min(occurred_at), max(occurred_at) FROM session_events
UNION ALL SELECT 'audit_logs.occurred_at', min(occurred_at), max(occurred_at) FROM audit_logs
ORDER BY 1;
\echo '## fk_orphans'
SELECT 'sessions->devices', count(*) FROM gaming_sessions g LEFT JOIN devices d ON d.id = g.device_id WHERE d.id IS NULL
UNION ALL SELECT 'sessions->customers', count(*) FROM gaming_sessions g LEFT JOIN customers c ON c.id = g.customer_id WHERE g.customer_id IS NOT NULL AND c.id IS NULL
UNION ALL SELECT 'invoices->sessions', count(*) FROM session_invoices i LEFT JOIN gaming_sessions g ON g.id = i.session_id WHERE g.id IS NULL
UNION ALL SELECT 'payments->invoices', count(*) FROM session_payments p LEFT JOIN session_invoices i ON i.id = p.invoice_id WHERE i.id IS NULL
UNION ALL SELECT 'payments->sessions', count(*) FROM session_payments p LEFT JOIN gaming_sessions g ON g.id = p.session_id WHERE g.id IS NULL
UNION ALL SELECT 'events->sessions', count(*) FROM session_events e LEFT JOIN gaming_sessions g ON g.id = e.session_id WHERE g.id IS NULL
UNION ALL SELECT 'device_status->devices', count(*) FROM device_status s LEFT JOIN devices d ON d.id = s.device_id WHERE d.id IS NULL
UNION ALL SELECT 'user_roles->users', count(*) FROM user_roles ur LEFT JOIN users u ON u.id = ur.user_id WHERE u.id IS NULL
UNION ALL SELECT 'user_roles->roles', count(*) FROM user_roles ur LEFT JOIN roles r ON r.id = ur.role_id WHERE r.id IS NULL
ORDER BY 1;
'@
$sections = @{}
$verifyStart = Get-UtcStamp
foreach ($side in @(@{ Name = 'source'; Db = $SourceDatabase }, @{ Name = 'restore'; Db = $RestoreDatabase })) {
    $text = Invoke-Psql $side.Db $verificationSql
    Set-Content -Path (Join-Path $OutputDir ("07_catalog_{0}.txt" -f $side.Name)) -Value $text -Encoding UTF8
    $map = [ordered]@{}; $current = $null
    foreach ($line in ($text -split "`r?`n")) {
        if ($line -match '^## (.+)$') { $current = $Matches[1]; $map[$current] = New-Object System.Collections.Generic.List[string]; continue }
        if ($null -ne $current -and $line -ne '') { $map[$current].Add($line) }
    }
    $sections[$side.Name] = $map
}

# pg_dump re-emits CHECK constraints and partial-index predicates as deparsed text. When that text is parsed
# again, PostgreSQL prints  col IN ('A','B')  as  ARRAY[('A'::varchar)::text, ...]  instead of
# (ARRAY['A'::varchar, ...])::text[] . Both forms are semantically identical; this normaliser maps both
# spellings to one form so that only real differences fail. Raw differences are still written to the report.
function ConvertTo-NormalizedDefinition([string]$s) {
    $s = [regex]::Replace($s, "\(('(?:[^']|'')*'::character varying)\)::text", '$1')
    $s = [regex]::Replace($s, "\(\(ARRAY\[([^\]]*)\]\)::text\[\]\)", '(ARRAY[$1])')
    return $s
}
$diffReport = New-Object System.Collections.Generic.List[string]
$n = 0
foreach ($key in $sections.source.Keys) {
    $n++
    $a = @($sections.source[$key]); $b = @()
    if ($sections.restore.Contains($key)) { $b = @($sections.restore[$key]) }
    $id = "V{0:D2}" -f $n
    $rawDiffers = (($a -join "`n") -ne ($b -join "`n"))
    if ($rawDiffers) {
        $na = @($a | ForEach-Object { ConvertTo-NormalizedDefinition $_ })
        $nb = @($b | ForEach-Object { ConvertTo-NormalizedDefinition $_ })
        if (($na -join "`n") -eq ($nb -join "`n")) {
            $changed = 0
            for ($i = 0; $i -lt $a.Count; $i++) { if ($a[$i] -ne $b[$i]) { $changed++ } }
            Add-Result $id "Reconcile $key" "PASS" ("{0} line(s) equivalent; {1} differ only in PostgreSQL deparse cast notation (expected, normalised)" -f $a.Count, $changed)
            $diffReport.Add("## $key  [EXPECTED: deparse-only cast notation; identical after normalisation]")
            for ($i = 0; $i -lt $a.Count; $i++) {
                if ($a[$i] -ne $b[$i]) { $diffReport.Add("source  " + $a[$i]); $diffReport.Add("restore " + $b[$i]) }
            }
            continue
        }
    }
    $diff = @()
    if (($a -join "`n") -ne ($b -join "`n")) {
        if ($a.Count -eq 0) { $diff = @($b | ForEach-Object { [pscustomobject]@{ SideIndicator = '=>'; InputObject = $_ } }) }
        elseif ($b.Count -eq 0) { $diff = @($a | ForEach-Object { [pscustomobject]@{ SideIndicator = '<='; InputObject = $_ } }) }
        else { $diff = @(Compare-Object -ReferenceObject $a -DifferenceObject $b -SyncWindow ([Math]::Max($a.Count, $b.Count) + 1)) }
        if ($diff.Count -eq 0) { $diff = @([pscustomobject]@{ SideIndicator = '<='; InputObject = '(same lines, different order)' }) }
    }
    if ($diff.Count -eq 0) {
        Add-Result $id "Reconcile $key" "PASS" ("{0} line(s) identical in source and restore" -f $a.Count)
    } else {
        Add-Result $id "Reconcile $key" "FAIL" ("{0} differing line(s)" -f $diff.Count)
        $diffReport.Add("## $key")
        foreach ($d in $diff) { $diffReport.Add(("{0} {1}" -f $(if ($d.SideIndicator -eq '<=') { 'source ' } else { 'restore' }), $d.InputObject)) }
    }
}
if ($diffReport.Count -eq 0) { $diffReport.Add("No differences in any reconciled section.") }
Set-Content -Path (Join-Path $OutputDir "08_reconciliation_differences.txt") -Value $diffReport -Encoding UTF8
$migrations = @($sections.restore['migration_history'])
if ($ExpectedMigration) {
    if (@($migrations | Where-Object { $_ -like "$ExpectedMigration|*" }).Count -eq 1) {
        Add-Result "R4" "Required EF migration present in restore" "PASS" $ExpectedMigration
    } else {
        Add-Result "R4" "Required EF migration present in restore" "FAIL" "$ExpectedMigration not found"
    }
}
$orphans = @($sections.restore['fk_orphans'] | Where-Object { $_ -notmatch '\|0$' })
Add-Result "R5" "No orphaned foreign-key rows in restore" $(if ($orphans.Count -eq 0) { "PASS" } else { "FAIL" }) ("{0} relationship(s) with orphans" -f $orphans.Count)
$invalid = @($sections.restore['invalid_indexes'])[0]
Add-Result "R6" "All restored indexes valid and ready" $(if ($invalid -eq '0') { "PASS" } else { "FAIL" }) "$invalid invalid index(es)"
$probeSql = @'
BEGIN;
CREATE TEMP TABLE drill_probe (probe text, outcome text) ON COMMIT DROP;
DO $probe$
DECLARE v_outcome text;
BEGIN
    BEGIN
        UPDATE gaming_sessions SET session_status = 'NOT_A_STATUS' WHERE id = (SELECT id FROM gaming_sessions ORDER BY id LIMIT 1);
        v_outcome := 'NOT ENFORCED';
    EXCEPTION WHEN check_violation THEN v_outcome := 'ENFORCED';
    END;
    INSERT INTO drill_probe VALUES ('check constraint (gaming_sessions.session_status)', v_outcome);
    BEGIN
        INSERT INTO session_payments (invoice_id, session_id, amount, idempotency_key)
        SELECT invoice_id, session_id, 1.00, idempotency_key FROM session_payments ORDER BY id LIMIT 1;
        v_outcome := 'NOT ENFORCED';
    EXCEPTION WHEN unique_violation THEN v_outcome := 'ENFORCED';
    END;
    INSERT INTO drill_probe VALUES ('unique constraint (session_payments.idempotency_key)', v_outcome);
    BEGIN
        INSERT INTO gaming_sessions (device_id, customer_name, session_status, applied_rate_name, applied_hourly_rate, allocated_duration_minutes, gst_percentage_snapshot)
        SELECT device_id, 'drill probe', 'ACTIVE', 'drill probe', 0, 1, 0 FROM gaming_sessions WHERE session_status = 'ACTIVE' ORDER BY id LIMIT 1;
        v_outcome := CASE WHEN FOUND THEN 'NOT ENFORCED' ELSE 'NO ACTIVE SESSION TO PROBE' END;
    EXCEPTION WHEN unique_violation THEN v_outcome := 'ENFORCED';
    END;
    INSERT INTO drill_probe VALUES ('partial unique index (one active session per gaming PC)', v_outcome);
    BEGIN
        INSERT INTO session_invoices (session_id, invoice_number, subtotal, total_amount) VALUES (gen_random_uuid(), 'DRILL-FK-PROBE', 1.00, 1.00);
        v_outcome := 'NOT ENFORCED';
    EXCEPTION WHEN foreign_key_violation THEN v_outcome := 'ENFORCED';
    END;
    INSERT INTO drill_probe VALUES ('foreign key (session_invoices.session_id)', v_outcome);
    BEGIN
        DELETE FROM session_payments WHERE id = (SELECT id FROM session_payments ORDER BY id LIMIT 1);
        v_outcome := 'NOT ENFORCED';
    EXCEPTION WHEN raise_exception THEN v_outcome := 'ENFORCED';
    END;
    INSERT INTO drill_probe VALUES ('ledger immutability trigger (session_payments delete)', v_outcome);
END
$probe$;
SELECT probe, outcome FROM drill_probe ORDER BY probe;
ROLLBACK;
'@
$probe = Invoke-Psql $RestoreDatabase $probeSql
Set-Content -Path (Join-Path $OutputDir "11_constraint_enforcement_probe.txt") -Value $probe -Encoding UTF8
$probeLines = @($probe -split "`n" | Where-Object { $_ -match '\|' })
$notEnforced = @($probeLines | Where-Object { $_ -notmatch '\|ENFORCED$' })
Add-Result "R8" "Constraints, unique indexes, FKs and ledger trigger enforced in restore (rolled-back probe)" $(if ($probeLines.Count -eq 5 -and $notEnforced.Count -eq 0) { "PASS" } else { "FAIL" }) (($probeLines | ForEach-Object { $_ -replace '\|', ': ' }) -join '; ')
$tsTypes = @($sections.restore['timestamp_column_types'])
$naive = @($tsTypes | Where-Object { $_ -like 'timestamp without time zone|*' })
Add-Result "R7" "All timestamp columns are timestamptz (UTC-safe)" $(if ($naive.Count -eq 0) { "PASS" } else { "FAIL" }) ($tsTypes -join '; ')

# ---------------------------------------------------------------- phase 6: application role readiness
if ($AppRole) {
    try {
        $roleInfo = Invoke-Psql $RestoreDatabase @"
SELECT rolname, rolcanlogin, rolsuper FROM pg_roles WHERE rolname = '$AppRole';
SELECT count(*) FILTER (WHERE has_table_privilege('$AppRole', c.oid, 'SELECT')), count(*) FILTER (WHERE has_table_privilege('$AppRole', c.oid, 'INSERT,UPDATE')), count(*) FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r';
SELECT count(*) FILTER (WHERE has_sequence_privilege('$AppRole', c.oid, 'USAGE')), count(*) FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'S';
"@
        Set-Content -Path (Join-Path $OutputDir "09_app_role_privileges.txt") -Value $roleInfo -Encoding UTF8
        $rl = $roleInfo -split "`n"
        if ($rl[0] -like "$AppRole|t|f") { Add-Result "A1" "Application role exists (login, not superuser)" "PASS" $rl[0] } else { Add-Result "A1" "Application role exists (login, not superuser)" "FAIL" $rl[0] }
        $tp = $rl[1] -split '\|'; $sp = $rl[2] -split '\|'
        if ($tp[0] -eq $tp[2] -and $tp[1] -eq $tp[2] -and $sp[0] -eq $sp[1]) {
            Add-Result "A2" "Application role privileges restored" "PASS" ("SELECT on {0}/{2} tables, INSERT+UPDATE on {1}/{2}, USAGE on {3}/{4} sequences" -f $tp[0], $tp[1], $tp[2], $sp[0], $sp[1])
        } else {
            Add-Result "A2" "Application role privileges restored" "FAIL" ($rl[1..2] -join ' / ')
        }
        $reads = Invoke-Psql $RestoreDatabase @"
SELECT 'customers', count(*) FROM customers;
SELECT 'gaming_pcs', count(*) FROM devices;
SELECT 'active_sessions', count(*) FROM gaming_sessions WHERE session_status IN ('CREATED','ACTIVE','PAUSED');
SELECT 'paid_net_total', coalesce(sum(amount), 0) FROM session_payments WHERE payment_status = 'PAID';
SELECT 'latest_payment_utc', max(paid_at) FROM session_payments;
SELECT 'session_transactions_view', count(*) FROM session_transactions;
"@ $AppRole
        Set-Content -Path (Join-Path $OutputDir "10_app_role_reads.txt") -Value $reads -Encoding UTF8
        Add-Result "A3" "Important read operations as application role" "PASS" (($reads -split "`n") -join '; ')
    } catch {
        Add-Result "A3" "Important read operations as application role" "FAIL" $_.Exception.Message
    }
} else {
    Add-Result "A1" "Application role checks" "NOT TESTED" "-AppRole not supplied"
}

$verifyEnd = Get-UtcStamp
$timings.verification_end_utc = Format-Stamp $verifyEnd
$timings.verification_seconds = [math]::Round(($verifyEnd - $verifyStart).TotalSeconds, 3)
$timings.restore_to_verified_seconds = [math]::Round(($verifyEnd - $t2).TotalSeconds, 3)

# ---------------------------------------------------------------- summary
$failed = @($results | Where-Object { $_.Status -eq 'FAIL' }).Count
$summary = [ordered]@{
    source_database = $SourceDatabase
    restore_database = $RestoreDatabase
    host = "$DbHost`:$DbPort"
    backup_file = $backupFile
    backup_sha256 = $hash
    timings = $timings
    checks = $results
    overall = $(if ($failed -eq 0) { 'PASS' } else { 'FAIL' })
}
$summary | ConvertTo-Json -Depth 5 | Set-Content -Path (Join-Path $OutputDir "summary.json") -Encoding UTF8
$md = New-Object System.Collections.Generic.List[string]
$md.Add("# Backup/restore drill summary"); $md.Add("")
$md.Add("| Item | Value |"); $md.Add("|---|---|")
$md.Add("| Source | ``$SourceDatabase`` |"); $md.Add("| Restore target | ``$RestoreDatabase`` |")
$md.Add("| Archive | ``$(Split-Path -Leaf $backupFile)`` ($size bytes) |"); $md.Add("| SHA-256 | ``$hash`` |")
foreach ($k in $timings.Keys) { $md.Add("| $k | $($timings[$k]) |") }
$md.Add(""); $md.Add("| ID | Check | Status | Detail |"); $md.Add("|---|---|---|---|")
foreach ($r in $results) { $md.Add(("| {0} | {1} | {2} | {3} |" -f $r.Id, $r.Check, $r.Status, ($r.Detail -replace '\|', '/'))) }
$md.Add(""); $md.Add("Overall: **$($summary.overall)**")
Set-Content -Path (Join-Path $OutputDir "summary.md") -Value $md -Encoding UTF8
Write-Log "Drill finished: $($summary.overall) ($failed failed check(s))."
if ($failed -gt 0) { exit 1 }
exit 0
