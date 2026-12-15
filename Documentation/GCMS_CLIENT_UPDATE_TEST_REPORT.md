# GCMS Client update test report

Date: 15 December 2026.

**Short answer.** The secure update path is built and tested with automated tests and a simulated PC. **It cannot be used on PC-04 yet.** Three things stand in the way, and none of them can be solved in code alone:

1. **No code-signing certificate exists.** Gaming PCs refuse any update that is not signed by a publisher they were told to trust. Every release so far (rc12, rc13, and the new build) is unsigned.
2. **PC-04 runs RC12.** RC12 cannot install updates and holds no trusted publisher. The new Client Setup must be installed on PC-04 **once, by hand**. After that, remote updates are possible.
3. **The trusted publisher must be set up on the server and the PCs** (steps below).

I did not weaken any check to get around this. SHA-256, signature, publisher and HTTPS checks are all still required.

## What was wrong

| # | Problem | Evidence |
|---|---|---|
| 1 | The server could not host a package at all. | PC-04 was sent `https://ROOPESH:5022/updates/GCMS-1.0.2.13.exe`, an address typed by hand; the server answered 404. |
| 2 | The dashboard asked the operator to type a version, a URL and a hash. | `device-operations.tsx` (old dialog). |
| 3 | A package that passed every check would have been reported as **SUCCEEDED "ready for installation" without installing anything**. | No installer launcher was registered in the Agent. |
| 4 | Setup could not run without a window, so an Agent could not start it. | `App.xaml` always opened the wizard. |
| 5 | The Agent had no trusted publisher; Setup never set one. | `TrustedUpdateSignerSha256` empty on every PC. |
| 6 | The default command lifetime (5 minutes) was shorter than a download plus install. | Server default. |
| 7 | The Agent restarts during an update, so its final answer was lost and the command ended as UNKNOWN. | Command journal converted cancellation to UNKNOWN. |

## What was built (no new command engine)

The existing `UPDATE_CLIENT` command and `ClientUpdateCoordinator` are used throughout.

**Server**

- **Package hosting.** `Backend/Services/ClientUpdateCatalog.cs`, `Backend/Controllers/ClientUpdatesController.cs`.
  - Stored in `%ProgramData%\GamingCafe\ClientUpdates\<version>\GamingCafe.ClientSetup.exe` (or the folder in `ClientUpdates:Directory`).
  - **Upload** (`POST /api/client-updates/packages`) is for the owner role (SUPER_ADMIN) only, limited to 256 MB, written as a stream. The server reads the version from the file, computes the SHA-256 itself, checks it is a Windows program, and reads the signer. A version that exists cannot be replaced. Every upload and removal is audited.
  - **List** (`GET /api/client-updates/packages`) for SUPER_ADMIN and ADMIN: version, size, signed or not, publisher, and the reason if it cannot be sent.
  - **Download** (`GET /api/client-updates/packages/{version}/download`) only for an enrolled, approved device with a current credential, and only for an eligible package. Each download or refusal is recorded as a security event.
- **Eligible = signed and from an approved publisher.** Approved publishers are the SHA-256 hashes in `ClientUpdates:ApprovedSignerSha256`. An unsigned package is stored and listed, with its blocker shown, but can never be sent.
- **Dispatch checks** (`Backend/Services/Services.cs`): the operator chooses a stored release; the server builds the download address (HTTPS only, never loopback) and takes the hash from its own copy. Typed addresses and hashes are refused. The PC must be online, must run an older version (equal and older are refused), must have no paid session, and must have no conflicting command. The command lifetime is raised to at least 25 minutes.

**Dashboard.** The Update client dialog now shows a list of stored releases (version, size, signed and approved or "cannot be sent"), the publisher and the start of the SHA-256, and for the owner a file chooser to upload a release. There are no URL or hash fields. Colors are unchanged.

**Agent** (`Client/Agent/Updates/`)

- Checks before downloading: no customer session, a newer version, at least 1 GB free, no other update running.
- Downloads with the PC's own credential over the LAN-trusted connection.
- Verifies SHA-256, the Windows signature (whole chain), that the signer is one of the pinned publishers, and that the file version equals the requested one.
- Refuses to start if a customer session began during the download.
- Writes its state to disk (`update-state.json`), then starts the verified Setup **without a window** (`--unattended-upgrade --result <file>`).
- After the restart, the new Agent (`UpdateResumeService`) decides the outcome. **SUCCEEDED only when** it runs the requested version, the service is healthy and the Lock Screen has reconnected. Otherwise FAILED, with the installer's reason. A server replay of the old command is ignored while this is pending.
- If the installer reports success but the old Agent is still running after 5 minutes, that is a failure.

**Setup** (`Client/Setup/Services/UnattendedUpgrade.cs`, `Scripts/Deployment/Scripts/Install-ClientSuite.ps1`)

- Unattended mode upgrades only an existing, registered installation, at the server address it already has. It never interrupts a paid session. The existing script keeps device identity, approval and configuration, and rolls the files back if the install fails.
- A Setup that is itself validly signed by a publisher Windows trusts pins that publisher on the PC (`-TrustedUpdateSignerSha256`). An unsigned Setup pins nothing.

## Update lifecycle recorded on the server

Each stage is a visible entry in the command's log and a push event to the dashboard (`CommandProgress`). The PC sends them over its existing connection, and the server accepts them only from the PC that holds the unresolved update command.

| Stage | Reported by |
|---|---|
| Created, Dispatched, Acknowledged | Server (already existed) |
| `ELIGIBILITY_VERIFIED` | Agent, before download |
| `DOWNLOADING`, `DOWNLOAD_COMPLETED` | Agent |
| `PACKAGE_VERIFIED` (hash, signature, publisher, version) | Agent |
| `INSTALL_STARTED` | Agent, before the restart |
| `AGENT_RECONNECTED`, `VERSION_VERIFIED`, `SERVICE_HEALTH_VERIFIED`, `LOCKSCREEN_VERIFIED` | New Agent, after the restart |
| `COMPLETED` or `FAILED` (with reason, including "rolled back") | New Agent |

The update's state is written to disk before the restart, so the new Agent can finish the story and the evidence survives it. **I count 11 stages plus FAILED here; if your specification lists 13 named stages, the missing ones are not separate entries yet.** Rollback is done by the existing install script and shown as the FAILED reason; there is no separate ROLLED_BACK stage.

## Tests

| Test | Result |
|---|---|
| Package catalog: upload, duplicate, size, not-a-program, signer, delete, URL building | 17 passed (`ClientUpdateTests`) |
| Dispatch: needs a package, refuses typed address/hash, unsigned, unknown signer, same or older version, offline PC, conflicts; maintenance lease | passed |
| Hub progress: own unresolved update only, unknown stage, other PC's command, finished command | 8 passed |
| Agent: bad hash, untrusted signature, no launcher, customer session, same/older version, wrong file version, low disk, installer "success" but not replaced, installer failure, service stopped during install | passed |
| Agent after restart: success needs version, service and Lock Screen; Lock Screen missing; old version still running; no pending update | passed |
| Setup: unattended upgrade, failure recorded, not administrator, no saved server, no result path; signer pin only if provided | passed |
| Dashboard: choose a stored release, no typed fields, unsigned release disabled, upload only for owner | passed |
| Full suites | Server 484, security 29, Client 602 (4 skipped before this work), dashboard 529, PowerShell script tests 25 of 25, simulated-PC latency run |

A real signed-package test inside the unit tests signs nothing; it uses the signed `dotnet.exe` already on this PC and skips itself if that is missing.

## Not tested (needs real hardware or a certificate)

- A complete install of a signed package on a gaming PC: **blocked, no signing certificate.**
- That the Setup started by the Agent service survives the service being stopped by the installer. The Setup is a separate process that the service does not wait for. This is the part most likely to need a fix on the first real run. *Awaiting physical confirmation on a dedicated test PC.*
- The new signer-pinning step of the install script (`-TrustedUpdateSignerSha256`). It was syntax-checked, the existing 25 script test files still pass, and Setup's argument building is unit tested, but the step itself has not been run on a PC.
- Rollback of a failed real install (the install script's rollback has its own tests and passed).
- Update while a paid session is active (refused in tests; not tried on a PC).

## How to make remote updates work (owner steps)

1. **Decide on a code-signing certificate.** Either a commercial one, or an internal one made with `Build-ProductionRelease.ps1 -SigningMode Internal -AuthorizeInternalSigningCertificateGeneration` on a build PC. The private key must stay on the build PC. **I did not create one**: it needs your explicit approval. Do not reuse the LAN HTTPS certificate for this.
2. For an internal certificate, install its **public** certificate in each gaming PC's trusted store (Windows must trust the chain). Never copy the private key to a gaming PC.
3. Put the certificate's SHA-256 in the server setting `ClientUpdates:ApprovedSignerSha256`.
4. Build and sign a release, and install the signed Setup on PC-04 **by hand once**. Because it is validly signed and trusted, it pins its own publisher on the PC.
5. Upload the next signed release on the dashboard (Update client, owner only), choose it, and send it to a PC that has no session.

## Package location and signature status of this work

| Item | Value |
|---|---|
| Package store on the server | `%ProgramData%\GamingCafe\ClientUpdates\<version>\GamingCafe.ClientSetup.exe` (or `ClientUpdates:Directory`) |
| Packages uploaded to the live server | **None.** The live server was not changed. |
| Signature status of the new build (1.0.2-rc14) | **Unsigned** (internal testing candidate) |
| Build details | see the "Release 1.0.2-rc14" section below |

## PC-04 physical acceptance checklist (update)

All items: **awaiting physical confirmation.** Do these only on a PC with no customer.

- [ ] New Client Setup installed on PC-04 by hand; dashboard shows the new version.
- [ ] Update client dialog lists the signed release; an unsigned release cannot be chosen.
- [ ] Start an update with no session: stages appear one by one on the dashboard.
- [ ] After the restart the dashboard shows the new version and the Lock Screen is back.
- [ ] Starting an update during a paid session is refused with a clear message.
- [ ] Cutting the network during the download leaves PC-04 on the old version, working.

## Release 1.0.2-rc14

| Item | Value |
|---|---|
| Folder | `Release\GCMS-1.0.2-rc14-20261215-140240` (rc12 and rc13 are unchanged) |
| Installer, Agent, Lock Screen version | 1.0.2.14 (checked on the built files) |
| Installer SHA-256 | `64628FB6CAD4CB88869206AF48C2396B21FF040D3B2B5C10118EBADE0F0EE1BA` (matches `SHA256SUMS.txt`) |
| Source | base commit 52a263a plus uncommitted changes; working-tree fingerprint `5AFC609CD1C20D7BB69F9AD631D080266037A95D5F196EBD23A9935D44C0443C` |
| Signature | **Unsigned** internal testing candidate (33 unsigned artifacts, listed in `RELEASE-MANIFEST.json`) |
| Run on the development PC? | No. The installer was not run here (no Agent or kiosk install on this PC). |

