# R01 command lifecycle migration — not approved for operation

Migration: `20261204190000_CommandLifecycle`. The forward SQL is
[`11_command_lifecycle.sql`](../../Database/Scripts/11_command_lifecycle.sql).
It replaces the checks on `device_commands.command_status` and
`device_command_logs.event_type`, retaining all old values and adding
`SCHEDULED`, `REJECTED`, `UNSUPPORTED`, and `UNKNOWN`. No columns, indexes,
or records are added or removed. Existing Agents' statuses remain accepted.

The EF migration is embedded in the backend; the SQL script is included by
the existing release publishing script. The migration is intentionally
forward-only: old binaries may not understand new values even though the old
values remain valid. Upgrade the backend and schema together before using a
new Agent, and keep old Agents until the new backend is running.

The isolated workspace PostgreSQL instance on 127.0.0.1:55439 reported its
data directory as `C:/Users/Roope/OneDrive/Desktop/Gamingcafe1/.gcms-isolated-pg`.
The migration was applied to `gcms_integration_test` using its disposable
test role. Fresh and upgrade schema tests must pass on the final source before
any operational migration is considered.

Do not run the operational migration yet: the paid-session race and other R01
features are unresolved, and the mandatory operational backup, restore rehearsal,
writer shutdown, session checks, permission verification, and integrity checks
have not been completed. No operational backup or migration has been performed.
An operational execution command, downtime estimate, and rollback plan must be
reviewed against the actual deployment and backup before use. Rolling back binaries
alone cannot remove new status values; do not blindly downgrade the constraint or
restore over operational data.
