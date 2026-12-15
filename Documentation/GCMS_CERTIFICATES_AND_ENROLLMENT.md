# GCMS certificates and enrollment: what you need and what you can skip

Terms used here: **PC1** is the server and Admin PC. **PC2** is any gaming PC.

## Short answer

For a normal café network you need **one server certificate**, trusted once on each gaming PC, and a **maintenance password** per gaming PC. An enrollment code is a convenience. A code-signing certificate is only needed for remote client updates and to remove the Windows "unknown publisher" warning.

## Required

| Item | Where it is made | What you do | How often |
|---|---|---|---|
| Server HTTPS certificate (LAN certificate) | PC1: Admin, Settings, **LAN HTTPS Certificate & Trust** | Generate it, then restart the server | Once. It lasts 730 days by default (30 to 1825 allowed) |
| Trust for that certificate on each gaming PC | PC2: Client Setup, **Get certificate from server** | Type the pairing code shown on PC1. If they do not match, stop | Once per PC, and again after the server certificate is replaced |
| Maintenance password (not a certificate) | PC2: Client Setup | Set it and keep it safe. It opens emergency maintenance and the Recovery Center | Once per PC |

The pairing code is 20 characters taken from the certificate's SHA-256 fingerprint. It proves PC2 received your server's certificate and not another one. Only the public `.cer` file ever goes to a gaming PC. Never copy a `.pfx` or any private key to one.

## Automatic: leave it alone

| Item | What it does |
|---|---|
| Device identity certificate | Each gaming PC creates its own on first run and uses it to sign in to the server. It lasts 5 years and renews itself when it is within 30 days of expiring. Do not export, copy, import or delete it. |
| Device and Admin sign-in tokens | Issued and renewed by the server. |

Do not clone a gaming PC disk that already has the client installed: both copies would share one identity.

## Optional

| Item | Use it when | Without it |
|---|---|---|
| Enrollment code (Admin, **Devices**) | You want a new PC approved during setup. Valid for 5 minutes to 24 hours, for 1 to 20 PCs | Approve the PC by hand in **Device Approval**. Same result |
| Code-signing certificate | You want to send **Update client** from Admin, or want Windows to name the publisher of the installer | The installer works, but Windows warns "unknown publisher", and **Update client** always fails. Update PCs by running Setup on them |

### If you want remote "Update client"

Two things are needed, and Setup configures neither:

1. A signed installer, from a certificate the gaming PC trusts.
2. The SHA-256 fingerprint of that signing certificate listed on each gaming PC, in `C:\ProgramData\GamingCafe\agent_config.json`:

```json
"TrustedUpdateSignerSha256": [ "<64 hex characters>" ]
```

Restart the `GamingCafeClientAgent` service after editing. Take the fingerprint from the certificate itself, not from the file being installed.

## Not needed on a LAN

- A purchased (public authority) web certificate. It is only for a server reached over the internet.
- The .NET development certificate.
- Any certificate file on phones or customer devices for the gaming PCs to work.

## Separate secrets that are not certificates

The database password and the token signing key live in the server's `.env` file on PC1. Gaming PCs never need them. Do not copy `.env` to another PC or into a release.

## When the server certificate is replaced

1. Generate the new certificate on PC1 and restart the server.
2. On each gaming PC, trust the new one: run Client Setup again, or open the Recovery Center (Ctrl+Alt+Shift+F12), **Server & TLS**, and import the new public `.cer` after checking its fingerprint.
3. Check in Admin that every PC shows **Online**.

Note the expiry date when you generate the certificate and replace it before then. After it expires, gaming PCs stop connecting.
