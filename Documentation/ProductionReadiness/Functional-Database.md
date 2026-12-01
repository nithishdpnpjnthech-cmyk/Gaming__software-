# PostgreSQL functional results

PostgreSQL 16.16 ran as a separate loopback-only instance at 127.0.0.1:56431. The pre-existing PostgreSQL Windows service and its databases were untouched. Initialization used a fresh directory. The sandbox rejected pg_ctl startup, so the same isolated cluster ran through postgres.exe directly. The cluster was shut down through pg_ctl.

| Case | Evidence | Status |
| --- | --- | --- |
| Fresh SQL bootstrap | Schema, seed, business-session schema and command patch applied in order with ON_ERROR_STOP. | PASS |
| Workflow persistence | Direct SQL confirmed APPROVED device, COMPLETED 75-minute PAID session, total 75.00, two invoices and two payment rows after the start and extension. | PASS |
| Constraint metadata | PostgreSQL catalog returned 25 primary keys, 31 foreign keys, 13 unique constraints and 54 check constraints in public. | PASS |
| API process restart | New process and JWT signing key. Fresh login recovered the same approved device and completed 75-minute session by ID. | PASS |
| PostgreSQL outage health body | After stopping only the isolated cluster, /api/health returned HTTP 200 with Degraded and databaseConnected false. The check asserted the failure indication in the response body. Status-only probes would still see HTTP 200. | PASS |
| Live health, inet/macaddr/cidr, transaction rollback and lifecycle | Existing real PostgreSQL suite executed and passed. Included in automated suite counts. | PASS |
| Customer persistence and row authorization | Existing real PostgreSQL suite exercised create, search and deactivate with administrator/staff checks. Included in automated suite counts. | PASS |
| Concurrent writes and broad constraint/null enforcement | Schema metadata and a real regression failure demonstrated one foreign-key check. Races, uniqueness conflicts, null cases across tables, constraint-by-constraint verification and simultaneous cash payment retries remain pending. | NOT TESTED |
| Upgrade and rollback on a previously installed database | Requires a representative disposable prior-version database snapshot and supported upgrade instructions. | BLOCKED |
| EF authored migrations | This checkout provisions with versioned SQL scripts. | NOT IMPLEMENTED |
