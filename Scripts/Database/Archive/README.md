# Archived database scripts

Nothing in this folder is run, embedded, tested or packaged. `Build-ProductionRelease.ps1` and
`Publish-GamingCafe.ps1` copy only `Scripts/Database/Scripts` and `Scripts/Database/Seeds`, so these files no longer
ship in the release package. They are kept for reference and can be moved back with `git mv`; the history is intact.

The schema is created and upgraded by the EF Core migrations in `Backend/Data/Migrations` and nothing else. The files
below are older, hand-run forms of those migrations.

## How "unused" was proven (2026-12-10)

For every `.sql` file under `Scripts/Database/Scripts` (and `maintenance/`) the repository was searched, by file name,
for references from: C# code, test code, `*.csproj` (`EmbeddedResource`/`Content`/`Link`), PowerShell/shell scripts,
the CI workflow, the frontend, and documentation outside `Documentation/Archive` and the point-in-time audit reports.
A file was archived only when that search found **no** reference at all. Files that something does use stayed where
they were, in particular:

| Kept in `Scripts/Database/Scripts` | Why |
|---|---|
| `06_branch_foundation_rollback.sql`, `07_stations_rollback.sql` | exercised by `BranchFoundationMigrationTests` / `StationMigrationTests` (tested rollbacks) |
| `03_session_schema.sql`, `10_baseline_ef_migration_history.sql`, `20_*.sql`, `21_*.sql` (forward) | referenced by deployment/dev scripts only, no code; kept because a script still runs them |
| `maintenance/branch_foundation_preflight.sql`, `maintenance/stations_preflight.sql`, `maintenance/grant_session_ordering.sql`, `maintenance/fail_expired_dispatched_commands.sql` | named in operator documents / release scripts / tests |
| every embedded script (`01_`, `04_business_session_schema.sql`, `05_` ... `16_auth_refresh_and_branch_scope.sql`, ...) | embedded into the API assembly and executed by a migration |

## Manifest

| File | What it was | Superseded by | Evidence of no use |
|---|---|---|---|
| `Scripts/04_business_session_schema_rollback.sql` | manual rollback of the 04 business schema | none needed; 04 is part of `InitialPostgreSqlSchema`, whose `Down()` refuses by design | named only in two audit reports (prose) |
| `Scripts/10_business_modules_and_arena_actions.sql` | hand-run copy of the business-modules DDL | `20261203202951_BusinessModulesAndArenaActions` (inline SQL) | no reference anywhere |
| `Scripts/10_business_modules_and_arena_actions_rollback.sql` | its rollback (drops the tables) | the migration's `Down()` | no reference anywhere |
| `Scripts/16_auth_refresh_and_branch_scope_rollback.sql` | rollback of staff refresh tokens / branch scope | the migration's `Down()` | no reference anywhere |
| `Scripts/17_branch_scope_business_modules.sql` | hand-run copy of the branch-scope columns | `20261208101000_BranchScopeBusinessModules` | no reference anywhere |
| `Scripts/17_branch_scope_business_modules_rollback.sql` | its rollback | the migration's `Down()` | no reference anywhere |
| `Scripts/18_membership_and_wallets_foundation.sql` | hand-run copy of the (experimental, compiled-out) membership foundation | `20261208102000_MembershipAndWalletsFoundation` (only built with `EnableExperimentalMembership=true`) | no reference anywhere |
| `Scripts/18_membership_and_wallets_foundation_rollback.sql` | its rollback | the migration's `Down()` | no reference anywhere |
| `Scripts/19_current_release_approved_migrations.sql` | EF-generated idempotent script of one earlier release's pending migrations (frozen snapshot, 229 lines) | `dotnet ef migrations script --idempotent` (see the upgrade runbook) | no reference anywhere; it is a point-in-time artifact, not a script anyone should run now |
| `Scripts/20_approved_game_launch_catalog_rollback.sql` | EF-generated rollback fragment | the migration's `Down()` | no reference anywhere (the forward 20_ script is still used by `Apply-InternalTestGameCatalogMigrations.ps1` and stayed) |
| `Scripts/21_game_catalog_artwork_rollback.sql` | EF-generated rollback fragment | the migration's `Down()` | no reference anywhere (forward 21_ stayed for the same reason) |
| `Stray/Backend_migration_upgrade.sql` | was `Backend/migration_upgrade.sql`: an old full `dotnet ef migrations script` output (1,529 lines) left in the API folder | regenerate it when needed; never edit or run an old copy | no code, script, test or csproj reference; named only in audit prose |
| `Stray/DocumentationArchive_migration_upgrade.sql` | was `Documentation/Archive/migration_upgrade.sql` (94 lines), originally at the repository root | same | same |

Do not run anything from this folder against a database. The scripts describe older schema states and know nothing
about later migrations (for example `19_` is the frozen output of an older `--idempotent` run and stops at the
migrations that existed then).
