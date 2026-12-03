# Production bug-fix report

Date: 2026-12-02

| Root cause | Correction | Verification status |
|---|---|---|
| The release builder looked for `GamingCafe.AgentSetup.exe`, but the Setup project declares `GamingCafeAgentSetup-x64.exe`. | Updated the required-artifact check to the real executable name. | FIXED BUT NOT VERIFIED — publishing requires the missing SDK. |
| The Setup project requires an embedded Agent payload, but the release builder did not pass `AgentPayloadPath`. | The builder now passes the just-published `Client/Agent/GamingCafe.ClientAgent.exe` to Setup publishing. | FIXED BUT NOT VERIFIED. |
| A client production connection template was not copied into the package. | The builder copies `agent_config.template.json` to `Client/Configuration`. | FIXED BUT NOT VERIFIED. |
| Dashboard online state had a fixed 15-second threshold while timeout processing was configurable. | The devices endpoint reads the validated `heartbeat_timeout_seconds` setting; invalid/missing values fall back to 15 seconds. | FIXED — compile/test pending SDK. |
| Every heartbeat rewrote `LastStatusChangeAt`, making state changes misleading. | Repository code changes that timestamp only when the reported power state changes. | FIXED — compile/test pending SDK. |
| Network-interface updates issued one query per NIC per heartbeat. | Repository code batches current interface lookup and writes a single unit of work. | FIXED — compile/test pending SDK. |
| The design-time DbContext contained a development password fallback. | EF tooling now requires `GAMINGCAFE_MIGRATIONS_CONNECTION`; the release builder supplies a connection-free metadata value only while creating the bundle. | FIXED — bundle build pending SDK. |
| Server configuration selected certificates by subject, which can be ambiguous. | Installation now validates expiry and configures Kestrel by exact LocalMachine thumbprint. | FIXED BUT NOT PHYSICALLY VERIFIED. |

No existing release directory was overwritten and no database was changed by this work.
