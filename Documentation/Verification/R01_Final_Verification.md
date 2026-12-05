# R01 final verification

## Operational migration — completed 2026-12-04

`20261204190000_CommandLifecycle` and `20261204200000_CommandObservation` were applied through the packaged guarded migration wrapper to `localhost:5432/gamingcafe_gcms` as its `postgres` owner. Immediately beforehand the database reported zero CREATED, ACTIVE, or PAUSED sessions, zero other connections, and no running backend processes or services. The administrator and target were verified; application configuration and identity were preserved.

Fresh protected backup: `.local/r01-operational-backup-20261204-final/gamingcafe_gcms.dump`, SHA-256 `1A75295E0C7E513118C7DBB1E7258107CC6154C5138C9712FC44E6304D36D7FF`; roles and global permissions: `globals.sql`, SHA-256 `ECADC0F720D239B4C540800DED1300058233F27DA131DB7FD83A4B680897CAE8`. Checksums were rechecked and the archive restored into the separate workspace PostgreSQL instance on 127.0.0.1:55439, database `gcms_r01_final_rehearsal`. Both migrations succeeded there before the operational application.

Before operational startup, 50 application tables matched the migrated restored copy by row count and full-row digest; 52 application-role relation privilege entries matched. Both migrations are present in EF history; both lifecycle constraints include the new statuses; `device_commands.result_payload` is nullable jsonb. The source Development backend using the existing user-secret JWT and database configuration started with the existing LocalMachine certificate. HTTP health/readiness on localhost:5268 returned 200; certificate-validated HTTPS health/readiness and the frontend endpoint on port 5022 returned 200 using loopback resolution for `192.168.29.98`.

The Vite development frontend and its proxied readiness endpoint also returned HTTP 200. The temporary PostgreSQL credential file was removed after verification. The host did not have `192.168.29.98` assigned during verification, so actual LAN/client connectivity and physical acceptance remain unverified. The existing deployment is Development mode, not a hardened production installation. Operational PostgreSQL reports `ssl=off`; hardened Production requires a separately planned and approved PostgreSQL TLS configuration and trust chain, without weakening VerifyFull. The previous production-configuration blocker below was superseded for this explicitly requested Development-mode LAN environment.

## Operational migration attempt — blocked before live migration

The corrected release is `Release/GamingCafe-Production-20261204-225306`. On the authorized operational migration attempt, PostgreSQL authenticated `postgres` as superuser and owner of `gamingcafe_gcms` on localhost:5432. The initial session query returned no CREATED, ACTIVE, or PAUSED sessions and no application writers were observed.

A protected backup was created under `.local/r01-operational-backup-20261204`: `gamingcafe_gcms.dump` SHA-256 `0791F8AA4526ED9F16C8CF704D6D382B41DC0C15163EB669DC6BB2F5DAA6D001` and `globals.sql` SHA-256 `5CC5D008387F4FB02C4DB326F57155B5E84C48F38FC53DC9A913B41AF19973B8`. Both hashes were independently rechecked. The archive was restored into `gcms_r01_rehearsal_20261204` on the workspace-only PostgreSQL cluster at port 55439. Both pending migrations were applied there using the packaged guarded migration wrapper. Counts and full-row hashes matched for 50 pre-existing application tables before and after the migration (excluding only the new nullable column); application-role table privileges matched for 52 relations. The packaged backend returned HTTP 200 for health and readiness in an isolated Development-mode smoke test.

This earlier attempt stopped before live migration because hardened Production configuration was unavailable. The later Development-mode operational migration and verification are recorded above.

Date: 2026-12-04

## Delivered changes

- Disruptive power commands and paid-session creation now share a PostgreSQL transaction-scoped advisory reservation (`session-power:<device-id>`).  The lock is held while the active-session/power-reservation check and row insert commit, so a concurrent request cannot pass a stale lookup.
- Offline non-Wake commands are durable `PENDING` commands and are replayed on Agent reconnect.  `PENDING`, `DISPATCHED`, and `SCHEDULED` reservations expire safely; scheduled power requests become `UNKNOWN`, not falsely successful.
- `GET_STATUS` stores a sanitized observation result on the command: identity, timestamp/currentness, LockScreen state and administrative lock, session entitlement, connection state, and available sleep/hibernate capabilities.
- Wake-on-LAN validates a six-byte MAC and selects a configured directed IPv4 broadcast address when a valid CIDR is supplied.  The command result continues to state only that the packet was transmitted, not that the PC woke.

## Database changes

New forward-only migration: `20261204200000_CommandObservation`.

SQL: `Database/Scripts/12_command_observation.sql`

```sql
ALTER TABLE device_commands ADD COLUMN IF NOT EXISTS result_payload jsonb;
```

The earlier `20261204190000_CommandLifecycle` migration is retained unchanged.  No historical rows, constraints, identities, enrollment data, or certificates are deleted.

## Isolated verification

The disposable PostgreSQL instance at `127.0.0.1:55439` was started from the workspace data directory and only its `gcms_integration_test` database was updated:

```powershell
$env:GAMINGCAFE_MIGRATIONS_CONNECTION = 'Host=127.0.0.1;Port=55439;Database=gcms_integration_test;Username=gcms_test'
dotnet ef database update --project backend/GamingCafeApi/GamingCafe.Api.csproj --startup-project backend/GamingCafeApi/GamingCafe.Api.csproj --no-build
```

The new PostgreSQL concurrency test passed: one of concurrent session start/power reservation wins and the other receives a conflict; both can never commit.

Final regression results:

| Suite | Passed | Failed | Skipped |
|---|---:|---:|---:|
| Backend | 85 | 0 | 0 |
| Agent and LockScreen | 46 | 0 | 0 |
| Security | 12 | 0 | 0 |
| PostgreSQL integration | 47 | 0 | 0 |
| Admin frontend | 56 | 0 | 0 |
| Node adapters | 10 | 0 | 0 |
| **Total** | **256** | **0** | **0** |

`dotnet build GamingCafe.slnx --no-restore` passed with zero warnings/errors. The frontend production build passed.

## Release package

Generated and checksum-verified package:

`Release/GamingCafe-Production-20261204-224158`

It contains the self-contained server, Admin frontend, Agent, LockScreen, setup wizard, migration executable, database scripts, installation/upgrade scripts, configuration templates, and `SHA256SUMS.txt`.

## Operational migration status

The initial target mismatch was traced to `.env`; the operational target was subsequently verified and migrated using the protected administrator credential. See the completed migration entry above.

Before any operational execution, resolve the target configuration and then run the controlled sequence from the packaged scripts: `Server/Scripts/Backup-Database.ps1`, restore to an isolated database using `Restore-Database.ps1`, run `GamingCafe.Migrations.exe` against the restored copy, verify records/permissions/health, then run `Server/Scripts/Apply-Migrations.ps1` only after the protected-session and writer-stop checks pass. The forward-only rollback is to restore the verified pre-migration backup and compatible binaries; do not run a destructive schema rollback against the live database.
