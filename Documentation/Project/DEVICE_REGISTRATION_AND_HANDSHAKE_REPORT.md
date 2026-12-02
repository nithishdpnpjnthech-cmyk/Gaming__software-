# Device registration and handshake report

Status: **FIXED AND AUTOMATED-TESTED** for authorization gates and revoked/expired credentials. Physical PC 2 handshake remains **NOT VERIFIED** in this workspace.

The agent registers a locally generated identity and certificate thumbprint, then remains `PENDING`. An authenticated administrator must inspect and approve the request. The agent requests a server challenge, signs it with its protected private key, and exchanges it once for a short-lived device JWT. SignalR accepts only approved devices with an active, unexpired matching credential; hub calls recheck that state.

There is no default administrator, no HTTP endpoint for first-admin provisioning, and no production seed with credentials. First admin provisioning is an elevated, interactive PC 1 operation after explicit migration. The provisioner rejects unauthorized operators, hashes passwords with BCrypt, serializes relational provisioning using a PostgreSQL advisory transaction lock, and writes a permanent marker.

Automated coverage includes unauthorized first-admin setup, successful hashed setup, repeated setup rejection, revoked-device hub rejection, and expired-credential heartbeat abort. The initial schema migration embeds roles/permissions but no user credential seed.

For a live run, retain the dashboard evidence of pending approval, approved status, challenge/login success, authenticated `/hubs/agent/negotiate`, and the agent log connection ID. Never record the JWT, database password, or private key in the report.
