# K01 LAN and VMware verification

Live status is **BLOCKED pending user confirmation of which VM is disposable and pre-test VMware GUI snapshot creation**.

## Discovered VMware Inventory (3 December 2026 — Read-Only)

Host drive `C:` has **`7.57 GB` free** (`229.82 GB` used); `VMnet8` NAT IP is `192.168.248.1/24`, `VMnet1` Host-only IP is `192.168.57.1/24`, WiFi IP is `192.168.1.16/24`. Zero VMs are currently running (`vmrun list` = 0; `vmrun listSnapshots` timed out/unresponsive).

| VM Folder / Display Name | Guest OS (`.vmx`) | Memory / vCPUs | Network | Disk Used | Snapshots (`.vmsd`) | Notes |
|---|---|---|---|---:|---:|---|
| `Windows 11 x64` | Encrypted (`.vmx` encrypted) | Encrypted | Encrypted | 37.94 GB | 0 | Encrypted VM; password required |
| `Windows 11 x64 (2)` | `windows11-64` | 4096 MB / 2 | `nat` | 17.84 GB | 0 | Unencrypted Windows 11 guest (likely candidate once authorized) |
| `Windows 11 x64 (3)` | Encrypted (`.vmx` encrypted) | Encrypted | Encrypted | 66.82 GB | 0 | Encrypted VM; password required |
| `Windows Server 2022` | `windows2019srvnext-64` | 2048 MB / 2 | `nat` | 0.01 GB | 0 | Empty VM shell (no OS installed) |
| `Windows Server 2022 (2)` | `windows2019srvnext-64` | 2048 MB / 2 | `nat` | 0.01 GB | 0 | Empty VM shell (no OS installed) |

## Pre-Authorized Host Staging Verified

- **Latest Client Agent Build:** `GamingCafe.ClientAgent.exe` (Release `win-x64`, self-contained single-file, `77,050,632` bytes, SHA-256 `3CB2C77CF77513C99A9AFFCA0E4917B66E034C77664766E1A2DCCC05AC7E4008`) staged outside repo.
- **Trusted HTTPS / WSS Backend Probe:** Verified against isolated DB `k01_vmware_ready_20261203` on `https://0.0.0.0:5199` (`LanTls:Host=PJN2026017`, cert thumbprint `55385C595A5E3DB46415BD6299075B2C87619D48`, public cert exported to `gcms-lan-server.cer`): `/api/health` = `200`, `/api/health/ready` = `200`, SignalR `/hubs/agent/negotiate` = `WebSockets,ServerSentEvents,LongPolling`, authenticated `wss://PJN2026017:5199/hubs/agent` = `Open` (3-byte handshake ack), and 0 errors in background services.

## VMware GUI Pre-Test Checklist (Since `vmrun` Is Unresponsive)

1. Confirm which VM is disposable (for example `Windows 11 x64 (2)`) and verify sufficient free disk space on `C:` (`7.57 GB` free currently; free extra space if needed before taking snapshots).
2. In **VMware Workstation GUI**, select the authorized VM -> **VM -> Snapshot -> Take Snapshot...** -> name it `pre-k01-agent-test`, then confirm it appears in **VM -> Snapshot -> Snapshot Manager**.
3. Power on the VM, verify Windows Administrator login, and verify **persistent Lock Screen enforcement is disabled** (do not run `Apply-LockScreenHardening.ps1` or install/enable Lock Screen takeover).
4. Verify guest-to-host connectivity over `VMnet8` NAT (`192.168.248.1`) or host name `PJN2026017` (`Test-NetConnection -ComputerName 192.168.248.1 -Port 5022`), import `gcms-lan-server.cer` into `Cert:\LocalMachine\Root` inside the guest, and verify `C:\ProgramData\GamingCafe\agent_config.json` has `"HeartbeatIntervalSeconds": 5` and `"UseHttps": true`.

## Manual Verification Procedure (Run Once Disposable Station/Snapshot Is Ready)

1. Prepare a disposable Windows test station and verify its recovery snapshot and independent administrator login. Leave persistent Lock Screen enforcement disabled.
2. Prepare an isolated PostgreSQL database. Apply the existing baseline migration and 20261203170000_K01LayoutsAndTelemetry. Set heartbeat_timeout_seconds to 15, Telemetry:FreshnessSeconds to 15 and Agent cadence to five seconds. Verify both database migration entries appear.
3. Configure DataProtection:KeyRingPath as an absolute directory writable by the backend Windows identity. Restrict directory ACLs to that identity and its authorized administrators, and retain DPAPI protection. Keep legacy keys preserved. Confirm there is a DPAPI-encrypted key file on startup and test restart using the same identity.
4. Configure trusted HTTPS using [TLS certificate setup](../Production/TLSCertificateSetup.md). Run the LAN certificate validation against the actual DNS/IP identity and confirm liveness and readiness return 200.
5. Register the disposable Agent and confirm a stable UUID across repeated registration. Verify STAFF sees status and receives 403 on lifecycle and layout mutations. Approve the Agent, complete the X.509 challenge and verify authenticated WSS.
6. Observe the first valid heartbeat, five-second cadence and normal timeout polling. An unaccepted or replayed heartbeat must leave last-seen unchanged. Reconnect with a new epoch and confirm observations from the former connection are rejected. Verify stale telemetry is identified after its own threshold and fresh telemetry replaces it.
7. Check that kiosk-only observations preserve last-seen. Set an admin maintenance lease and disconnect the Agent. Confirm expiry is audited and changes maintenance state without changing the session. Reconnect and verify session and kiosk recovery.
8. Create layouts and stations. Assign the device and attempt a competing assignment elsewhere. Confirm 409 and one persisted mapping. Move the device with the source station ID and current revision. Restart the candidate and confirm persistence. For a PostgreSQL restart check, use a disposable database instance. Avoid interrupting a PostgreSQL service hosting other databases.
9. Revoke the disposable test device. Verify its connection closes, its former JWT and challenge are rejected, and its mapping stays visible and unavailable until an administrator unassigns it. Confirm no physical operational station was affected.
10. Capture actual logs, timestamps, redacted request evidence and screenshots. Stop the candidate instance and restore the guest snapshot.

Rollback on a disposable database by reverting only the K01 migration to 20261202120000_InitialPostgreSqlSchema. Export any test layout or telemetry evidence before rollback. Rehearse restoring the original snapshot into a separate database for a full rollback. Leave the source gaming_cafe_db unchanged until separately authorized.

## Database upgrade and rollback commands

Run from the repository root with PostgreSQL 17 client tools and the release build available. Supply libpq credentials through your approved secret mechanism. The example uses a new isolated database. The incident in the [verification report](K01_Device_State_Approval_Layout_Verification.md) requires a separate source recovery decision before any production operation.

```powershell
$ErrorActionPreference = 'Stop'
$stamp = Get-Date -Format 'yyyyMMddHHmmss'
$backup = Join-Path $env:TEMP "gaming_cafe_db-$stamp.dump"
$target = "k01_release_$stamp"

pg_dump -w -Fc -d gaming_cafe_db -f $backup
if ($LASTEXITCODE -ne 0) { throw 'Backup failed.' }
createdb -w $target
if ($LASTEXITCODE -ne 0) { throw 'Isolated database creation failed.' }
pg_restore -w --exit-on-error -d $target $backup
if ($LASTEXITCODE -ne 0) { throw 'Isolated restore failed.' }
Get-FileHash -Algorithm SHA256 -LiteralPath $backup

. .\Deployment\Scripts\DatabaseTargetGuard.ps1

# Load an existing connection template through your approved secret mechanism.
# Never use $builder.ConnectionString = ... in PowerShell (DbConnectionStringBuilder implements IDictionary).
if ($target -notmatch '^k01_release_[0-9]{14}$') { throw 'Unsafe target.' }
$safeConnection = New-ValidatedDatabaseConnectionString -BaseConnectionString $env:ConnectionStrings__DefaultConnection -TargetDatabase $target
Set-ValidatedMigrationEnvironment -ConnectionString $safeConnection -ExpectedDatabase $target | Out-Null
$identity = Assert-PostgresConnectionTarget -ConnectionString $safeConnection -ExpectedDatabase $target
Write-Host "Verified isolated target: $($identity.Database) on $($identity.Host):$($identity.Port) as $($identity.Username)"

dotnet ef migrations list --project backend/GamingCafeApi --configuration Release --no-build
if ($LASTEXITCODE -ne 0) { throw 'Migration inspection failed.' }
dotnet ef database update --project backend/GamingCafeApi --configuration Release --no-build
if ($LASTEXITCODE -ne 0) { throw 'Migration failed.' }
dotnet ef database update --project backend/GamingCafeApi --configuration Release --no-build
if ($LASTEXITCODE -ne 0) { throw 'Repeat migration failed.' }
psql -X -w -v ON_ERROR_STOP=1 -d $target -c "UPDATE system_settings SET setting_value='15'::jsonb WHERE setting_key='heartbeat_timeout_seconds';"
if ($LASTEXITCODE -ne 0) { throw 'Isolated timeout update failed.' }

# Start and probe the isolated backend in a separate terminal with these settings.
$env:ConnectionStrings__DefaultConnection = $safeConnection
$env:Telemetry__FreshnessSeconds = '15'
# Supply the approved Jwt settings and a protected key directory for this identity.
dotnet run --project backend/GamingCafeApi --configuration Release --no-build
```

Probe with `Invoke-WebRequest <trusted-backend-url>/api/health` and `Invoke-WebRequest <trusted-backend-url>/api/health/ready`. Both must return 200. Check the migration history and the configured timeout, then run the device, telemetry and layout flows in the [contract](../Integration/K01_J05_M03_API_Contracts.md). Confirm there are no recurring database exceptions. For production deployment, use the approved release bundle and the same target checks under separate authorization.

For a K01-only rollback on the disposable copy, stop that backend and use the guarded isolated connection above:

```powershell
dotnet ef database update 20261202120000_InitialPostgreSqlSchema --project backend/GamingCafeApi --configuration Release --no-build
if ($LASTEXITCODE -ne 0) { throw 'K01 rollback failed.' }
# Reapply on the isolated copy to rehearse repeatability.
dotnet ef database update --project backend/GamingCafeApi --configuration Release --no-build
if ($LASTEXITCODE -ne 0) { throw 'K01 reapply failed.' }
```

The K01 down migration removes the new layout and telemetry objects and their data. To recover the full pre-upgrade schema, stop the affected application, create a separate recovery database, and restore the pre-upgrade dump with `pg_restore -w --exit-on-error -d <new-recovery-database> <pre-upgrade-dump>`. Compare data and reconcile any post-backup writes before pointing an approved pre-upgrade backend at that copy. Retain the original database and obtain authorization before any production cutover.
