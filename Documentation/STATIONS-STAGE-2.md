# Stage 2 — stations

Apply Stage 1 before Stage 2. No change was made to RC1, tax policy, pricing rates, packages or coupons in this stage.

## Read-only preflight and fixture results

Run `Scripts/Database/Scripts/maintenance/stations_preflight.sql` against a **restored copy after Stage 1 and before Stage 2**. It uses a repeatable-read, read-only transaction. It reports affected/related table counts, device branch presence, candidates and exclusions, prospective normalized collisions with resolved codes, unmapped sessions and invoice/payment totals by currency.

The following dry run used an isolated PostgreSQL 16 cluster and synthetic fixtures. It did not use production records.

| Check | Before | After Stage 2 | After rollback |
|---|---:|---:|---:|
| Branch / customer / rates / packages | 1 / 1 / 2 / 4 | 1 / 1 / 2 / 4 | 1 / 1 / 2 / 4 |
| Devices with / without branch | 7 / 0 | 7 / 0 | 7 / 0 |
| Sessions | 4 | 4 | 4 |
| Invoice rows / payment rows | 2 / 2 | 2 / 2 | 2 / 2 |
| Invoice total / payment total (INR) | 180.00 / 180.00 | 180.00 / 180.00 | 180.00 / 180.00 |
| Stations / linked / flagged for type review | 5 candidates / 3 planned links / 5 planned flags | 5 / 3 / 5 | Table removed |
| Mapped / unmapped sessions | 4 candidates / 0 | 4 / 0 | Station column removed |
| Normalized code collisions | 1 group / 2 devices | 2 distinct suffixed codes | Station table removed |

| Fixture device | Session before and after | Stage 2 disposition |
|---|---|---|
| `PC-STANDARD-01` | Active; original device unchanged | Linked station, `PC-STANDARD-01~...0001` |
| `PC STANDARD 01` | Paused; original device unchanged | Linked station, `PC-STANDARD-01~...0004` |
| `PC-LEGACY-05` | No history in dry run | Linked station |
| `PC-RETIRED-02` | Completed; original revoked device unchanged | Inactive, unlinked historical station |
| `PC-REJECTED-06` | Completed; original rejected device unchanged | Inactive, unlinked historical station |
| `PC-PENDING-03`, `PC-REJECTED-07` | No history | Excluded because neither was approved and neither had session history |

Normalization uppercases and converts runs of non-alphanumeric characters to hyphens. Each member of a collision group receives a separator and the device UUID without hyphens. Blank normalized codes use `STATION` and the same suffix. The separator cannot occur in a normalized base code. The 83-character field accommodates the existing 50-character device code and full suffix.

## Runtime contract

- Every backfilled station has `PC_STANDARD` and `needs_type_review = true`. Enrolling and approving a new device provisions a linked, review-required station if it has no station yet. Reapproving a device with an existing station does not silently replace an operator's assignment. Reject/revoke detach the current link and retain historical station and device IDs.
- Read stations using `GET /api/stations`, or query `SELECT id, code, display_name, station_type, device_id FROM stations WHERE needs_type_review ORDER BY code;`. After inventory review, call `PATCH /api/stations/{id}/type` with `{"stationType":"PS5"}`, for example. Sending `PC_STANDARD` confirms the default and clears the marker. The supported types are `PC_STANDARD`, `PC_HIGH_END`, `PS5`, `XBOX`, and `VIP`; extending the catalog requires an explicit API and constraint change.
- `POST /api/stations` creates an unassigned station. `PUT /api/stations/{id}/device` with `{"deviceId":"<guid>"}` assigns an approved same-branch device. Sending `{"deviceId":null}` unlinks it. One device can be linked to one station. Assignment changes are blocked while the affected device or station has an active/paused session. Admin and Super Admin can write; Staff can list. Station mutations audit the actor and before/after values.
- `POST /api/sessions/start` still accepts the existing device-only payload and returns the existing response shape. An optional `stationId` resolves its assigned device. Supplying both requires a match. The database resolves the legacy mapping at insert time, validates the active link, retains both IDs and enforces one active/paused session per station.
- Later RC1 adapter work belongs in **Floor map** (station IDs, assignments and review markers), **Sessions** (station selection with legacy device compatibility), and **Device approval** (show station linkage and expose audited assign/review actions). The single-branch selector also remains deferred.

## Backup and rehearsal on a separate test cluster

Run at the repository root with PostgreSQL client tools on PATH. Configure separate production and test service entries. The restored copy must be an unused database on a **non-production** cluster. No migration command below is to be run against production until explicitly approved.

```powershell
$realDb = 'service=gcms-production'
$testAdmin = 'service=gcms-test-admin'
$copyDb = 'service=gcms-test-admin dbname=gcms_station_stage2_review'
$backup = Join-Path $PWD ('gcms-pre-stations-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.dump')

pg_dump --format=custom --file $backup --dbname $realDb
if ($LASTEXITCODE -ne 0) { throw 'Backup failed' }
pg_restore --list $backup
if ($LASTEXITCODE -ne 0) { throw 'Backup archive could not be read' }

createdb --maintenance-db=$testAdmin gcms_station_stage2_review
if ($LASTEXITCODE -ne 0) { throw 'Copy database creation failed' }
pg_restore --exit-on-error --no-owner --no-privileges --dbname $copyDb $backup
if ($LASTEXITCODE -ne 0) { throw 'Backup restore failed' }

psql -X --dbname $copyDb -P pager=off -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/maintenance/stations_preflight.sql
if ($LASTEXITCODE -ne 0) { throw 'Copy preflight failed' }
psql -X --dbname $copyDb -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/07_stations.sql
if ($LASTEXITCODE -ne 0) { throw 'Copy migration failed' }
psql -X --dbname $copyDb -P pager=off -v ON_ERROR_STOP=1 -c "SELECT s.id, s.device_id, t.code, t.device_id AS currently_linked_device FROM gaming_sessions s JOIN stations t ON t.id = s.station_id ORDER BY s.id;" -c "SELECT count(*) AS stations, count(device_id) AS linked, count(*) FILTER (WHERE needs_type_review) AS needs_review FROM stations;" -c "SELECT 'invoices' AS source, currency, count(*), sum(total_amount) FROM session_invoices GROUP BY currency UNION ALL SELECT 'payments', currency, count(*), sum(amount) FROM session_payments GROUP BY currency;"
if ($LASTEXITCODE -ne 0) { throw 'Copy verification failed' }
psql -X --dbname $copyDb -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/07_stations_rollback.sql
if ($LASTEXITCODE -ne 0) { throw 'Copy rollback failed' }
```

If the backup predates Stage 1, apply Stage 1 **to the copy** before the preflight. Review the actual restored-copy results before authorizing a real run. Treat dumps and preflight output as restricted operational data.

## Real apply and rollback commands — for later approval

Take a fresh verified backup using the preceding `pg_dump` and restore steps. Schedule a quiet window and stop app writers before the schema change. Deploy the Stage 2 backend only after migration succeeds.

```powershell
psql -X --dbname $realDb -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/07_stations.sql
if ($LASTEXITCODE -ne 0) { throw 'Stage 2 apply failed' }
```

To reverse immediately, stop app writers, take another backup, and switch to the pre-Stage-2 backend before resuming service. The rollback refuses to discard station changes, reviewed types, or sessions whose station differs from the original device-derived mapping. If refused, preserve station data and reconcile before choosing a rollback strategy. Roll back dependent later stages first.

```powershell
psql -X --dbname $realDb -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/07_stations_rollback.sql
if ($LASTEXITCODE -ne 0) { throw 'Stage 2 rollback failed or was refused by the guard' }
```

## Verification

The full solution passed on isolated PostgreSQL with the Stage 2 schema: **71 .NET tests** (23 backend, 13 agent, 23 integration, 12 security), with no failures or skips. The **6 frontend adapter tests** also passed. Stage 2 integration coverage includes reversibility and history, normalization collisions, same-branch and single-device constraints, downgrade refusal, independent station-index contention with distinct devices, concurrent legacy/station start requests, the existing device-only HTTP payload with active/paused/completed records, and station review/assignment authorization and audit.
