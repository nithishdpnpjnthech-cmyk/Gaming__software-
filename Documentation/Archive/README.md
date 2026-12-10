# Archive

Historical acceptance reports, audits and one-off review scripts, moved here from the repository root during the
Stage 1 restructure (see [IMPLEMENTATION_TRACKER.md](../IMPLEMENTATION_TRACKER.md)).

These files are kept as written. Paths inside them refer to the layout **before** the restructure
(`backend/GamingCafeApi`, `frontend/GamingCafeAdmin`, `client/GamingCafe*`, `Database/`, `Deployment/`, `Tools/`, `docs/`);
the mapping to the current layout is in the tracker. The same applies to `Documentation/Verification`,
`Documentation/Audit` and `Documentation/Audits`.

`LegacyTestProjects/` holds four old duplicate test projects that were tracked under `Tests/GamingCafe.*.Tests` but were
never part of the solution. They are not built. Their two unique test files were moved into the active test projects (`Backend/Tests/BackendTests/AgentHubSequenceTests.cs`, `Client/Tests/Phase2To7Tests.cs`); the rest are older copies of tests that exist in the active projects.
