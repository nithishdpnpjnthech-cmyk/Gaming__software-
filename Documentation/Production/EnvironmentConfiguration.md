# GCMS environment configuration (.env)

Applies to GCMS 1.0.2 (rc2 and later), on the Admin Server (PC1) or a development workstation. Gaming PCs (PC2) do not use `.env` files. Their endpoint is set by `GamingCafe.ClientSetup.exe` or by the authorized migration described below.

## 1. Files

| File | Read by | Written by | In Git |
|---|---|---|---|
| `Backend\.env` | Backend, automatically, when it starts from the `Backend` folder (`dotnet run`, VS Code, `Start-LocalGCMS.ps1`, `Start-LanGCMS.ps1`); the installed service reads `.env` beside `GamingCafe.Api.exe` | `Configure-GCMS.ps1` | No (ignored) |
| `Backend\.env.<environment>` | Backend, after `Backend\.env` (for example `.env.development`) | by hand, optional | No |
| `Frontend\.env` | Vite (`npm run dev`), the start scripts | `Configure-GCMS.ps1` | No |
| `Frontend\.env.local` | Vite; it may add keys but must not change the endpoint (see section 5) | by hand, optional | No |
| `Backend\.env.example`, `Frontend\.env.example` | people | repository | Yes |
| `Backend\appsettings.LanTls.json` | Backend: the protected certificate approval | the Certificate Manager / `Invoke-GcmsCertificateLifecycle.ps1` | No |
| `.local\config-profiles\<Local/Lan/Production>\{Backend,Frontend}.env` | `Configure-GCMS.ps1` | `Configure-GCMS.ps1` (saved profiles) | No |
| `.local\config-backups\<time>\` | people (restore) | `Configure-GCMS.ps1`: the files it replaced | No |

At start-up the Backend prints one line naming the environment, TLS mode, endpoint, the files it loaded and where the database connection came from. It never prints secret values:

```
GCMS configuration: environment Development; TLS mode LanCertificate; endpoint https://GCMS-SERVER:5022; files ...\Backend\.env; database PostgreSQL, connection from user-secrets.
```

## 2. Precedence (lowest to highest)

1. `appsettings.json`, `appsettings.<Environment>.json`, and development user-secrets.
2. `.env` files (`Backend\.env`, then `Backend\.env.<environment>`).
3. The `GCMS_*` translations (section 3).
4. `appsettings.LanTls.json`: the certificate approval. It is loaded only by the real Backend process, not by test hosts.
5. The listener chosen by `GCMS_TLS_MODE`.
6. Process environment variables.
7. Command-line arguments.

The environment (`Development` / `Staging` / `Production`) comes from `ASPNETCORE_ENVIRONMENT` or `DOTNET_ENVIRONMENT` when one is set. Otherwise it comes from `GCMS_ENVIRONMENT` in `Backend\.env`.

`GCMS_CONFIG_DIR` (an absolute directory) is an explicit opt-in for services and tools. When it is set, the Backend reads `.env`, `.env.<environment>`, `Backend\.env` and `Backend\.env.<environment>` from that directory instead of its content root.

## 3. Variables

Unknown `GCMS_` names stop the Backend with an error (typo protection).

| Variable | Meaning | Maps to |
|---|---|---|
| `GCMS_ENVIRONMENT` | `Development`, `Staging` or `Production` | the host environment (when not set by the process) |
| `GCMS_TLS_MODE` | `DevelopmentCertificate`, `LanCertificate` or `Production` | the listener (below) |
| `GCMS_SERVER_HOST` | The name clients use. Local: `localhost`. LAN: the PC name in the approved certificate | checked against the approval |
| `GCMS_SERVER_IP` | Optional IPv4 address the approval expects (IP endpoints) | checked against the approval |
| `GCMS_LISTEN_ADDRESS` | LAN listener: `0.0.0.0` means all IPv4 and IPv6 addresses (dual stack), or a single address | `LanTls:ListenAddress` |
| `GCMS_BACKEND_HTTPS_PORT` | HTTPS port (default 7071 Local, 5022 LAN) | `urls` / LAN listener |
| `GCMS_BACKEND_HTTP_PORT` | Local mode only: HTTP port on localhost; `0` or `off` disables it | `urls` |
| `GCMS_DATABASE_PROVIDER` | `InMemory` (Development only) or `PostgreSql` | `UseInMemoryDatabase` |
| `GCMS_ALLOWED_ORIGINS` | Comma-separated CORS origins | `AllowedCorsOrigins:N` |
| `GCMS_LOG_LEVEL` | `Verbose`, `Debug`, `Information`, `Warning` or `Error` | `Serilog:MinimumLevel:Default`, `Logging:LogLevel:Default` |
| `GCMS_DATA_PROTECTION_KEYS` | Absolute key-ring folder | `DataProtection:KeyRingPath` |
| `GCMS_JWT_ISSUER`, `GCMS_JWT_AUDIENCE` | Token names (not the signing key) | `Jwt:Issuer`, `Jwt:Audience` |
| `GCMS_API_URL`, `GCMS_FRONTEND_PORT` | Shared Frontend values in a `GCMS_CONFIG_DIR` `.env` (proxy target and port when Frontend\.env does not set them); the Backend ignores them | Vite |
| Other `Section__Key` | Any ASP.NET Core setting (`__` becomes `:`) | the setting |

**TLS modes:**
- **`DevelopmentCertificate`:** Development only. Listens on `https://localhost:<HTTPS>` and `http://localhost:<HTTP>` with the trusted .NET development certificate. LAN TLS is disabled, and a non-localhost host is refused.
- **`LanCertificate`:** uses the certificate approved in the Certificate Manager. The host, IP and port in `.env` must match `appsettings.LanTls.json`. On a mismatch, the Backend refuses to start and names the command that fixes it.
- **`Production`:** requires the Production environment.

**Always rejected in `.env`:**
- `LanTls__Thumbprint` and `LanTls__Subject`: only the Certificate Manager approves a certificate.
- `Kestrel__*`.

**Rejected in Production `.env` files:** `ConnectionStrings__*` and `Jwt__SecretKey`. They come from the protected Server configuration. In Development the connection string comes from user-secrets.

**Deliberately not in `.env`:**
- The heartbeat interval is a gaming-PC Agent setting (`HeartbeatIntervalSeconds`, default 5 s).
- The offline timeout is the database setting `heartbeat_timeout_seconds` (Admin > Settings; default 15 s, range 10–3600).
- Tax (`billing.tax_percent`, `billing.tax_method`) is set in Admin > Settings. Sessions are refused until both are set.

**Frontend (`Frontend\.env`):**
- `VITE_DEV_PORT`: the Vite port. Startup fails if the port is busy.
- `VITE_DEV_PROXY_TARGET`: the Backend origin for `/api` and `/hubs`.
- `VITE_API_BASE_URL`: only for a separately hosted dashboard.
- `VITE_APP_ENVIRONMENT`: the profile that wrote the file (`Local`, `Lan`, `Production`). `Test-GCMSConfiguration.ps1` reports ACTION REQUIRED when it disagrees with the Backend's TLS mode (files mixed by hand).
- `GCMS_NODE_EXTRA_CA_CERTS`: the approved public certificate (PEM) for Node in LAN mode. It is read by `Start-LanGCMS.ps1`, never by the browser.

Every `VITE_` value is visible to anyone who opens the dashboard. Never put secrets in them. `Test-GCMSConfiguration.ps1` fails on secret-looking `VITE_` variables.

## 4. Choosing and changing the configuration

```powershell
.\Configure-GCMS.ps1 -Mode Local                      # localhost, development certificate, in-memory database
.\Configure-GCMS.ps1 -Mode Lan                        # two-PC operation: lists Wi-Fi/Ethernet adapters, asks which one
.\Configure-GCMS.ps1 -Mode Lan -NonInteractive        # picks the adapter with a default gateway
.\Configure-GCMS.ps1 -ListAdapters [-IncludeVirtualAdapters]
.\Configure-GCMS.ps1 -Mode Lan -HttpsPort 5023        # change the port (needs a certificate approval change, printed)
.\Test-GCMSConfiguration.ps1                          # read-only PASS / FAIL / ACTION REQUIRED / NOT CONFIGURED report
```

`Configure-GCMS.ps1` writes `Backend\.env` and `Frontend\.env` together, so the proxy target always matches the Backend endpoint. It backs up the replaced files and saves the profile. Keys it does not manage, except `GCMS_` and `VITE_` keys, are kept.

**When the LAN IP address changes (Wi-Fi/DHCP)** with the hostname endpoint (the default): if the approved certificate names the host and the host resolves to the new address, nothing changes. Rerun `.\Configure-GCMS.ps1 -Mode Lan` to confirm, and gaming PCs keep connecting by name.

**Changing to a different host, IP endpoint or port** needs an approved certificate change. `Configure-GCMS.ps1` prints the elevated command and runs it only with `-ApplyCertificateChange` from an elevated shell. Alternatively, use the Certificate Manager > Change endpoint:

```powershell
& .\Scripts\Deployment\Scripts\Invoke-GcmsCertificateLifecycle.ps1 -Action ChangeEndpoint -ServerHostname GCMS-SERVER -Port 5022 -AdministratorAuthorized
```

Moving an already registered gaming PC to the new endpoint keeps its identity. No re-registration is needed. Run this as administrator on the gaming PC (no certificate file to copy):

```powershell
.\Set-AgentEndpoint.ps1 -ServerHost GCMS-SERVER -ServerPort 5022 -FetchFromServer -PairingCode <code shown on the Admin PC>
```

The **pairing code** is the first 20 hex digits of the certificate's SHA-256, for example `BD97-7E18-CC86-B2BE-6556`. The Admin PC shows it in `Start-LanGCMS.ps1`, `Configure-GCMS.ps1 -Mode Lan` and Certificate Manager > Certificate details. The gaming PC reads the certificate the server presents (without trusting it) and installs it only if the code matches and the certificate names the server, is for server authentication only, is not a CA and has no private key. The `-PublicCertificate <file.cer> -ExpectedSha256 <full fingerprint>` form still works.

Alternatively, rerun `GamingCafe.ClientSetup.exe` with the new server values (Get certificate from server, type the pairing code, Trust server): it migrates a registered PC the same way.

## 5. Frontend `.env.local`

Vite lets `.env.local` override `.env`. A stale LAN IP left in `.env.local` used to keep the dashboard pointing at an old address. GCMS now refuses to start Vite when `.env.local` sets `VITE_DEV_PROXY_TARGET`, `VITE_DEV_PORT` or `VITE_API_BASE_URL` to a value that differs from `.env`. The error names both values. To fix it, remove the line from `.env.local`.

## 6. Start and stop

| Workflow | Start | Stop | Notes |
|---|---|---|---|
| Local (localhost) | `.\Start-LocalGCMS.ps1 [-WithAgent] [-PreviewLockScreen]` | `.\Stop-LocalGCMS.ps1` | In-memory database. `-WithAgent` starts the isolated development Agent (`.local\dev-agent`, its own identity, IPC pipe and logs; power, update and kiosk actions disabled). The Lock Screen preview is a normal window. |
| LAN (two PCs) | `.\Start-LanGCMS.ps1 [-VerifyLogin (Get-Credential)]` | `.\Stop-LanGCMS.ps1` | Validates the approved certificate, the `appsettings.LanTls.json` match and the trust PEM before starting. Vite gets `NODE_EXTRA_CA_CERTS`. Prints the gaming-PC setup values (host, port, `.cer` path, SHA-256, Client Setup path). |

Both start scripts record only the processes they start (PID and start time) and stop only those. VS Code offers the same actions under **Tasks: Run Task > GCMS: …**, and debug configurations under **Run and Debug** (Backend reading `Backend\.env`; isolated development Agent).

Certificate validation is never disabled: there is no `NODE_TLS_REJECT_UNAUTHORIZED=0` and no trust-all callback.

## 7. Hostname fallback when the approved IP disappears

When the previously approved IP disappears, the Backend can keep serving with a certificate-matched DNS hostname, but only if DNS resolves that hostname to an active local IPv4 address and the certificate still covers the original approved IP. This does not update a client that was configured with the old IP. Migrate such clients with `Set-AgentEndpoint.ps1` or Client Setup (section 4). An IP-only binding still stops and requires an endpoint review.
