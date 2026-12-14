# R02 bug and fix tracker

| ID | Finding | Status |
|---|---|---|
| R02-01 | `GetObservation` previously labelled inferred desired state as observed physical state, even with no companion connected. | Changed to `UNKNOWN`; automated regression added. Actual physical observation remains unimplemented. |
| R02-02 | Session events have no durable authoritative sequence or revision. Local semaphore/version guards do not establish server ordering. | Open; coordinate a versioned K02 contract, replay/reconnect semantics and older-Agent compatibility before implementation. |
| R02-03 | UI countdown decrements on dispatcher ticks, which can be delayed. | Open; monotonic deadline and suspend/restart behavior require coordinated K02 tests and policy. |
| R02-04 | Failed reconnect recovery locks and clears the in-memory session; durable offline entitlement recovery is missing. | Open; approved offline policy required before changing behavior. |
| R02-05 | IPC command confirmation is an application acknowledgement, not proof of a physically secured desktop. | Partial fix: accepted LOCK/UNLOCK returns `UNKNOWN` with an explanation; independently observed state and reconciliation remain open. |
| R02-06 | An interrupted durable command was reported as FAILED even if its physical outcome was unknown. | Fixed to return durable `UNKNOWN` without retry; K03 reconciliation remains open. |
| R02-07 | A running backend locks normal build/release outputs. | Fixed for build verification: a fresh timestamped package `Release/GamingCafe-Production-20261206-143748` completed with checksum and installer/script validation. The running backend was not stopped and this is not deployment approval. |
| R02-08 | A delayed end/expiry event for an earlier session or another device could clear the active session. | Improved: every Agent session snapshot and end/expiry event now checks configured device and the tracked session. Ordering within the same session still needs an authoritative revision. |
| R02-09 | UNKNOWN power outcomes immediately released the session reservation and unacknowledged dispatches were classified EXPIRED. | Partial fix: reserve UNKNOWN until deadline and classify unconfirmed dispatch as UNKNOWN. Safety beyond the deadline needs reconciliation design and K03 review. |
| R02-10 | Oversized acknowledgement JSON was truncated, producing invalid JSONB and a failed database write. | Fixed: invalid or oversized JSON is rejected before status changes; valid payload remains intact. |
| R02-11 | Release script reused its source fingerprint variable for a documentation path. | Fixed variable collision; a fresh candidate must pass full release preflight. |
