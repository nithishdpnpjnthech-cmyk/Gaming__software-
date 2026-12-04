# K01 device state, approval and layout verification

| Jira field | Value |
| --- | --- |
| Task | K01, GCMS device state, approval permissions and layout APIs |
| Assignee | Karthik Veerappan |
| Priority / Due Date | Highest / 4 December 2026 |
| Checkout | `Dev-kar` at `fabe917`, up to date with `origin/Dev-kar` (offline check) |
| Authorization | Developer-authorized implementation and isolated verification on 3 December 2026 |
| Status | **Verification complete in isolated environment; ready for code/owner review** (pending formal Role/J05/M03/Project Head sign-off, DB retention decision, and physical VMware/Windows Agent run) |

## Branch and recovery checkpoint

- Working tree snapshot (staged, unstaged, and untracked files prior to final fixes) saved outside the repository in conversation scratch checkpoint without modifying `main` or creating commits/pushes.
- Previously staged and untracked K01 changes, Task 575/576 security fixes, and teammate changes were preserved.

## Acceptance traceability

| Requirement | Implementation and verification |
| --- | --- |
| Secure device management | `SUPER_ADMIN` and `ADMIN` can approve, reject, revoke, and set maintenance; `STAFF` can read pending/device state and receives 403 on mutations. Device JWTs cannot access human management endpoints (403 active, 401 revoked). Real PostgreSQL tests verify concurrent registration, duplicate rejection (409), serialized approve/reject race, revoked JWT rejection on SignalR/HTTP, challenge denial, and re-registration block (409). |
| Heartbeat sequencing and freshness | New authenticated SignalR connection persists `observation_epoch` without modifying `last_seen_at`. Heartbeat history, `last_seen_at`, `device_telemetry`, and `DEVICE_STATUS_CHANGED` outbox commit in one `DeviceWriteTransaction`. Old-epoch and non-monotonic/replayed heartbeats return `STALE_SEQUENCE` without touching `last_seen_at`. Measured offline latency at 15s timeout: **15.09 s – 15.34 s**. |
| Independent state and telemetry | Connectivity, maintenance (`IsMaintenance`/`MaintenanceUntilUtc` and `MaintenanceExpiresAtUtc`), desired/observed kiosk state, gaming session state, and telemetry freshness (`Telemetry:FreshnessSeconds`, default 15s) remain independent. `DeviceObservationValidation` rejects `NaN`, `Infinity`, out-of-range percentages, oversized strings, >128 NICs, and invalid MAC/IP/CIDR while preserving null sensor fields. |
| J05 persistence and API | `LayoutsController`, `LayoutService`, `LayoutRepository`, `PcLayout`, `PcStation` enforce name/geometry bounds, unique `(layout_id, name)`, global unique `device_id`, `ON DELETE RESTRICT` for mapped devices, atomic cross-layout move, revision optimistic concurrency (409), revoked-device visibility (`available: false`) and assignment rejection (409), restart persistence, and durable `LayoutChanged` outbox events. |
| Notifications | `NotificationOutboxDispatcher` claims `PENDING` rows with `FOR UPDATE SKIP LOCKED`, retries with exponential backoff up to `MaxAttempts`, and emits `DeviceStatusChanged`, `DeviceMaintenanceChanged`, `KioskStateUpdated`, and `LayoutChanged` without exposing JWTs/credentials. |
| Database target safeguards & incident | Incident in `gaming_cafe_db` investigated read-only (see `K01_Database_Migration_Incident_Report.md`). Fail-closed C# (`DatabaseTargetGuard`, `GamingCafeDbContextFactory`, `[ModuleInitializer]` test guards) and PowerShell (`DatabaseTargetGuard.ps1`, `Apply-Migrations.ps1`, `Backup-Database.ps1`, `Restore-Database.ps1`) safeguards added and tested. |

## Database verification (Isolated)

- PostgreSQL `17.11`:
  - `k01_verify_fresh_20261203`: Verified clean migration (`20261202120000_InitialPostgreSqlSchema` + `20261203170000_K01LayoutsAndTelemetry`), repeat migration (no-op), rollback to `20261202120000_InitialPostgreSqlSchema` (confirmed `pc_layouts`, `pc_stations`, `device_telemetry` dropped), and reapply.
  - `k01_verify_upgrade_20261203`: Restored verified pre-incident backup (`%TEMP%\gcms-k01-final-20261203170544\gaming_cafe_db.dump`), applied migrations, verified preserved counts (`1` user, `2` devices, `4` audit logs, `2` session rates, `4` session packages), and verified `heartbeat_timeout_seconds = 15`.
- Source `gaming_cafe_db` remained at `90` seconds and its before/after table row-count fingerprint was identical across the entire verification run.

## Build, security, and test evidence

| Check | Result |
| --- | --- |
| Debug & Release builds (`GamingCafe.slnx`) | Passed (`0` errors, `0` code warnings; `6` `NU1900` offline vulnerability-feed warnings) |
| Active solution (`GamingCafe.slnx`, Release) | **118 passed, 0 failed, 0 skipped** (`Api.Tests`: 63, `Agent.Tests`: 30, `SecurityTests`: 12, `IntegrationTests`: 13) |
| Standalone `Tests/GamingCafe.Api.Tests` | **23 passed, 0 failed, 0 skipped** |
| Standalone `Tests/GamingCafe.Agent.Tests` | **22 passed, 0 failed, 0 skipped** |
| Standalone `Tests/GamingCafe.SecurityTests` | **17 passed, 0 failed, 0 skipped** |
| Standalone `Tests/GamingCafe.IntegrationTests` | **5 passed, 0 failed, 0 skipped** |
| PowerShell Database Target Guard tests | **10 passed, 0 failed** (`Tests/DatabaseTargetGuard.Tests.ps1`) |
| PowerShell LAN Certificate checks | **8 passed, 0 failed** (`Tests/Test-LanCertificate.Tests.ps1`) |
| Isolated Kestrel & DPAPI / HTTPS / WSS | HTTP liveness `/api/health` (`200`), readiness `/api/health/ready` (`200`), OpenAPI `/openapi/v1.json` (`200`), DPAPI key `key-29faecd9-8dbe-49eb-83dd-b51da411e20f.xml` reused on restart. Trusted `LanTls` probe (`PJN2026017:5199`, cert `55385C595A5E3DB46415BD6299075B2C87619D48`): `/api/health` (`200`), `/api/health/ready` (`200`), SignalR negotiate + authenticated `wss://` (`Open`, 3-byte handshake ack), `0` background/DB errors. |
| Online NuGet vulnerability check | **Passed (Online Verified)** — `dotnet restore --force-evaluate` and `dotnet list ... package --vulnerable --include-transitive` against `https://api.nuget.org/v3/index.json` reported **0 vulnerable direct or transitive packages** across all 9 active solution projects and all 4 standalone test projects. |
| Physical Windows Agent / VMware test | **BLOCKED** — 5 VMs discovered (`Windows 11 x64` encrypted, `Windows 11 x64 (2)` 17.84 GB unencrypted, `Windows 11 x64 (3)` encrypted, two 0.01 GB Server 2022 shells); all have 0 snapshots, `vmrun listSnapshots` is unresponsive, `C:` has `7.57 GB` free, and VM modification awaits user authorization. Latest `GamingCafe.ClientAgent.exe` (`3CB2C77C...`) is built and staged. |
| `git diff --check` | Passed (0 whitespace/conflict marker errors). |

## Deployment and approvals

- Follow [K01_LAN_VMware_Verification_Runbook.md](K01_LAN_VMware_Verification_Runbook.md) and [K01_J05_M03_API_Contracts.md](../Integration/K01_J05_M03_API_Contracts.md).
- Pending decisions & approvals:
  1. Source database `gaming_cafe_db` retention decision (retain applied migrations recommended; remove leaked synthetic device `RBAC-1abc25b7f60b49489e2b2f0a4b5fe321`; RBAC review of 42 added `role_permissions` = 35 `colon:case` + 7 `ADMIN` `dot.case`).
  2. Authorization to change `gaming_cafe_db` `heartbeat_timeout_seconds` from `90` to `15` and `heartbeat_interval_seconds` from `30` to `5`.
  3. User confirmation of disposable VMware guest, pre-test GUI snapshot, and Phase 12 physical Windows Agent run.
  4. Formal RBAC role-permission approval, J05 owner contract approval, M03 owner contract/rollout approval, Billing owner review, and Project Head sign-off before marking Jira K01 Done.
