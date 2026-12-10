# Stage 1 — branch foundation

Stage 1 adds the DEFAULT branch, with timezone `Asia/Kolkata` and 18% inclusive tax, and a required, indexed foreign key on devices, customers, gaming sessions, session rates and session packages. PostgreSQL's constant column default supplies the branch to existing rows and to inserts from the unmodified application. Invoices and payments continue to link to their branch through the session. This stage adds no routes, EF model changes, station records, pricing behavior or RC1 selector changes.

- Apply: `Scripts/Database/Scripts/06_branch_foundation.sql`
- Rollback: `Scripts/Database/Scripts/06_branch_foundation_rollback.sql`
- Preflight: `Scripts/Database/Scripts/maintenance/branch_foundation_preflight.sql`
- xUnit: `Backend/Tests/IntegrationTests/BranchFoundationMigrationTests.cs`

## Dry run on isolated PostgreSQL 16

Used the repository's infrastructure and business schema with synthetic fixture rows, on a separate loopback cluster. No deployed database was contacted. The migration, rollback and dedicated xUnit test passed. xUnit checks preservation of row contents (excluding the new branch field), the DEFAULT backfill, the branch foreign key and a legacy insert that omits `branch_id`.

| Check | Before | After Stage 1 | After rollback |
|---|---:|---:|---:|
| Branches | Table absent | 1 | Table absent |
| Devices / customers / sessions | 3 / 1 / 2 | 3 / 1 / 2 | 3 / 1 / 2 |
| Rates / packages | 2 / 4 | 2 / 4 | 2 / 4 |
| Invoices / payments | 2 / 2 | 2 / 2 | 2 / 2 |
| Session / invoice / payment totals (INR) | 180.00 / 180.00 / 180.00 | 180.00 / 180.00 / 180.00 | 180.00 / 180.00 / 180.00 |
| Sessions mapped to a prospective station / unmapped | 2 / 0 | 2 / 0 | 2 / 0 |
| Prospective station-code collisions | 0 | 0 | 0 |
| Blank / over-32-character candidate codes | 0 / 0 | 0 / 0 | 0 / 0 |

The active fixture session (ID ending `0001`) retained its approved device `PC-STANDARD-01`; the completed fixture session (ID ending `0002`) retained its revoked device `PC-RETIRED-02`. The pending device with no session history was excluded from station candidates. The preflight tests prospective codes using trim, uppercase, and the planned 32-character limit. It does not create or assign stations. The fixture results cannot confirm whether real device codes collide.

**Test count:** 1 xUnit migration test passed. The manual PostgreSQL up/down dry run also passed. The rest of the solution was outside this stage's database test scope.

## Backup and repeat the dry run with a real-data copy

Run from the repository root. The examples use PostgreSQL client tools on PATH. Use a PostgreSQL service file or password file for credentials. The test cluster must be separate from production, and the copy database name must be unused. Treat dumps and preflight output as restricted operational data.

```powershell
$realDb = 'service=gcms-production'
$copyAdmin = 'service=gcms-test-admin'
$copyDb = 'service=gcms-test-admin dbname=gcms_branch_stage1_review'
$backup = Join-Path $PWD ('gcms-pre-branch-' + (Get-Date -Format 'yyyyMMdd-HHmmss') + '.dump')

pg_dump --format=custom --file $backup --dbname $realDb
if ($LASTEXITCODE -ne 0) { throw 'Backup failed' }
pg_restore --list $backup
if ($LASTEXITCODE -ne 0) { throw 'Backup archive could not be read' }

createdb --maintenance-db=$copyAdmin gcms_branch_stage1_review
if ($LASTEXITCODE -ne 0) { throw 'Copy database creation failed' }
pg_restore --exit-on-error --no-owner --no-privileges --dbname $copyDb $backup
if ($LASTEXITCODE -ne 0) { throw 'Backup restore failed' }

psql -X --dbname $copyDb -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/maintenance/branch_foundation_preflight.sql
if ($LASTEXITCODE -ne 0) { throw 'Copy preflight failed' }
psql -X --dbname $copyDb -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/06_branch_foundation.sql
if ($LASTEXITCODE -ne 0) { throw 'Copy migration failed' }
psql -X --dbname $copyDb -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/maintenance/branch_foundation_preflight.sql
if ($LASTEXITCODE -ne 0) { throw 'Copy verification failed' }
psql -X --dbname $copyDb -v ON_ERROR_STOP=1 -c "SELECT code, time_zone, tax_percent, tax_inclusive FROM branches;"
if ($LASTEXITCODE -ne 0) { throw 'Copy branch verification failed' }
```

Compare before/after counts, payment sums and session/device links. Review candidate normalization collisions, overlong codes and any unmapped sessions before approving a real run. Schedule the migration in a quiet window. PostgreSQL must take table locks while adding constraints and indexes, and the script aborts if a lock wait exceeds five seconds.

## Real database commands for later approval

After reviewing the restored-copy results, take and verify a fresh backup using the backup steps above. Apply using an authorized database role only after explicit approval.

```powershell
psql -X --dbname $realDb -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/06_branch_foundation.sql
if ($LASTEXITCODE -ne 0) { throw 'Stage 1 migration failed' }
```

If Stage 1 alone must be reversed, back up again and apply the rollback below. Roll back any later dependent stages first. The rollback refuses to discard additional branches and drops only the Stage 1 branch schema and references.

```powershell
psql -X --dbname $realDb -v ON_ERROR_STOP=1 -f Scripts/Database/Scripts/06_branch_foundation_rollback.sql
if ($LASTEXITCODE -ne 0) { throw 'Stage 1 rollback failed' }
```

## Preview for the later pricing stage

No rates, packages or coupons were changed in Stage 1. The existing seed schedules below are the proposed starting point. Copy the reviewed current values from the database being migrated if they differ from seed values.

| Station type | Proposed source | Seed hourly / weekend / peak (INR) |
|---|---|---|
| PC_STANDARD | Standard Gaming / branch default | 60 / 80 / 90 |
| PC_HIGH_END | VIP Simulator Lounge, assumed premium tier | 120 / 150 / 180 |
| VIP | VIP Simulator Lounge | 120 / 150 / 180 |
| PS5, XBOX | Branch default fallback until console-specific rates are supplied | 60 / 80 / 90 |

Keep the existing peak window and weekend precedence, and lock the selected rate at session start. Keep existing three- and five-hour packages unchanged. Add Night Pass separately in Stage 3 at INR 650 for 480 minutes, one per session, with a branch-local start from 22:00 inclusive to midnight exclusive. Later pricing mutations require old/new audit values, with SUPER_ADMIN and ADMIN as writers and STAFF read-only.

**Worked GST example:** An inclusive price of ₹650.00 with a 10% coupon yields a ₹65.00 discount and a ₹585.00 total. Calculate the included tax after discount: ₹585.00 × 18 ÷ 118 = ₹89.237288…, rounded to **₹89.24**. The taxable base is **₹495.76**, and the customer pays **₹585.00**.
