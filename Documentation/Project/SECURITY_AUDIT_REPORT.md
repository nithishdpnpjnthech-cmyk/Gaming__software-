# Security audit report

Date: 2026-12-02

## Implemented controls

- Production requires HTTPS-only Kestrel endpoints, TLS 1.2/1.3, HTTPS CORS origins, and `SSL Mode=VerifyFull` for PostgreSQL.
- Server TLS certificates are selected by LocalMachine thumbprint; the generation script places the chosen hostname and LAN IP in SANs, exports only a public `.cer`, and does not disable validation.
- The first administrator has no default password and no HTTP bootstrap endpoint. An elevated local interactive command requires a migrated, empty installation, bcrypt-hashes the password, and permanently closes bootstrap after use.
- Device identity is DPAPI-protected with `LocalMachine` scope and restricted ProgramData ACLs. Approved active credentials are required for challenge issue, login, hub connection, heartbeat, command acknowledgement, and re-authentication.
- Device challenges expire and are consumed once. JWT validation includes issuer, audience, signing key, and expiry; hub connections close on authentication expiry.
- Enrollment and authentication endpoints use rate limiting. Revocation invalidates credentials, notifies tracked local hub connections, and hub calls recheck credentials.

## Findings awaiting live validation

| Item | Status |
|---|---|
| Certificate chain trust, SAN hostname/IP matching, and expiry handling on PC 2 | NOT VERIFIED |
| Authenticated HTTPS, actual WSS upgrade with WebSockets-only transport, heartbeat and revocation delivery | NOT VERIFIED |
| PostgreSQL TLS and least-privilege permissions | BLOCKED |
| Release package scan and checksum verification | BLOCKED |

Never record database passwords, device private keys, JWTs, or exported private server certificates in documentation or the client package.
