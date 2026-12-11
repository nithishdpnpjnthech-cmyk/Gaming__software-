# Jira 1107 K04 — API security regression and remaining gaps

The [owner-approved RSA-PSS follow-up](#l-owner-approved-rsa-pss-follow-up) records the current development status. The original assessment and advisory evidence below are retained as the opening review.

## A. Executive summary

**Assignee:** `karthik.vpjntech` · **Due:** 9 December 2026 · **Review:** 10 December 2026

Original requirements are to confirm RSA-PSS and coordinate compatible migration with R03 if mandatory, run dependency advisory checks and document remediation or accepted risks, and coordinate integration and test contracts with R03 before attaching reviewed changes and test evidence. The original acceptance criterion is to attach authorized and denied operation results and record any issue that blocks release.

Local development delivered a targeted backend dependency pin, a fix for persisted outbox diagnostics, and a regression matrix. The advisory scan completed for the reviewed package inventories. Application regression and physical-PC testing were deferred. RSA-PSS policy and R03 owner review are pending. Release clearance remains pending a resolved dependency graph, a patched packaged runtime, and verified acceptance evidence. Jira remains open.

## B. Requirement completion matrix

| Workstream | Opening status | Current status and work completed | Source and verification | Remaining dependency and acceptance |
|---|---|---|---|---|
| 01 — RSA-PSS and compatible migration | Policy approval pending, current wire contract implemented | RSA-PSS REQUIREMENT UNCONFIRMED. Statically traced backend and Agent compatibility and documented transition options. | `Services.cs`, `DeviceIdentity.cs`, `R02_Final_Verification.md`. Static review only. | Security/Project Head policy decision and R03 migration approval if mandatory. Acceptance pending. |
| 02 — dependency advisories and remediation | Current scan and mitigation unrecorded | Queried OSV for 570 public version coordinates. Pinned the confirmed affected backend dependency to the published fixed patch. | `GamingCafe.Api.csproj`, five local NuGet assets graphs, two npm locks, OSV, NuGet registry. Scan executed. Patched graph not resolved or tested. | Owner restore, repeat advisory checks, verify embedded runtimes and repackage. Risk acceptance pending if release proceeds before remediation. |
| 03 — R03 integration and test contracts | Coordination pending | Prepared current and conditional migration contracts, verification and rollback criteria. | Section E, backend/Agent paths cited there. Static review only. | R03 owner review, approval and evidence attachment pending. |
| Regression preparation — supporting workstream | New Jira 1107 evidence absent | Prepared expected authorized and denied cases and corrected the persisted diagnostic disclosure. | Sections F and G. Static review only. | Application execution and release decision pending. |

## C. RSA-PSS assessment

The current proof algorithm is RSA/SHA-256 with **PKCS#1 v1.5 padding**. Both sides sign or verify the UTF-8 bytes of the hexadecimal challenge string, not the decoded nonce. `AuthService.CreateDeviceChallengeAsync` generates 32 cryptographically random bytes, emits 64 hex characters and sets a five-minute lifetime. It stores one outstanding challenge per device in process memory and replaces it on reissue. Challenges are bound to the approved device record, device code and active registered SHA-256 certificate thumbprint. `AuthenticateDeviceAsync` checks the exact challenge, verifies the proof and atomically removes the matching cached entry before issuing a device JWT. A concurrent replay can succeed at most once. Expiry, process restart and replacement invalidate outstanding proof state. Route challenge and proof to the same API process.

The posted certificate is Base64 DER; the signature is hex. `VerifyChallengeSignature` checks the certificate validity window, matches the SHA-256 certificate hash in constant time, requires an RSA public key of at least 2048 bits and verifies with explicit padding. `DeviceIdentityManager` generates RSA-2048 for new identities and validates loaded identities against their certificate. It protects persisted identity material with Windows DPAPI LocalMachine and existing filesystem access controls. `SignChallenge` returns the SHA-256 PKCS#1 v1.5 signature as hex. The DTO exposes no padding selector and the server does not fall back to other algorithms.

**RSA-PSS REQUIREMENT UNCONFIRMED.** `Documentation/Verification/R02_Final_Verification.md` and `Documentation/Verification/R01_R02_Traceability.md` record PKCS#1 v1.5 retention pending policy approval. `Documentation/Audits/GCMS_Complete_Project_Audit_2026-12-07.md` reports the same open decision. No approved RSA-PSS mandate, cutover window, downgrade policy or supported-version contract was found locally. The R02 note's proposed dual verification is not owner approval. No cryptographic behavior changed in this Jira.

Key paths: `backend/GamingCafeApi/Controllers/AuthControllers.cs`, `backend/GamingCafeApi/Services/Services.cs`, `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs`, `client/GamingCafeClientAgent/Communication/ApiClient.cs`, `client/GamingCafeClientAgent/Security/DeviceIdentity.cs` and `client/GamingCafeClientShared/DTOs/SharedDtos.cs`.

## D. Dependency advisories

On 10 December 2026, OSV answered every queried public coordinate from the two npm locks and the existing NuGet assets for the backend, Agent, Setup, Lock Screen and Shared library. The two React entry points share the admin dependency graph. There were **470 npm version coordinates with no matches** and **100 NuGet version coordinates with one match** in this scan. The lookup sent public package names and exact versions only. No manifests, secrets, private names or source code were sent. The scope is the eligible public coordinates in the checked files. Unresolved coordinates, SDK/service installations and deployed bundles are outside those scan counts. Historical audit reports were not used as current evidence.

| Package and component | Advisory and range | Exposure and disposition | Verification and release impact |
|---|---|---|---|
| `Microsoft.Bcl.Cryptography 10.0.2` — backend transitive dependency of `Microsoft.IdentityModel.Tokens 8.19.2` | **High, CVSS 7.5**, GHSA-jhxf-6qff-p2jg / CVE-2026-128145. .NET 10 package range `>=10.0.0, <10.0.16`. Fixed `10.0.16`. [OSV advisory](https://osv.dev/vulnerability/GHSA-jhxf-6qff-p2jg) | Advisory describes excessive CPU work processing crafted JSON or CBOR. The resolved assembly is present in the API dependency graph; exact vulnerable call-path reachability was not demonstrated. HTTP throttles are partial mitigation and do not replace the patch. Added a direct patch-level override in the API project. NuGet confirmed the fixed version is published. [NuGet package](https://www.nuget.org/packages/Microsoft.Bcl.Cryptography/10.0.16) | **Remediation prepared, unresolved and NOT TESTED.** The on-disk assets still show 10.0.2 because restore was prohibited. Block release until resolved graph and release artifacts are verified. Risk acceptance pending with release/security owner. |
| Deployment runtime exposure — same advisory | .NET 10 runtime packages `10.0.0–10.0.15`, fixed `10.0.16`. Standalone System.Text.Json and System.Formats.Cbor have corresponding affected ranges in the same advisory. | Local installed runtime inventory reported 10.0.16 for .NET, ASP.NET Core and Windows Desktop. Production scripts produce self-contained server, agent, lock screen, setup and migration bundle artifacts. Packaged runtime versions were not inferred from the installed runtime. | Verify embedded versions on all shipping artifacts, rebuild with patched runtime packs and repeat the advisory scan. Affected or unknown runtime packs block release clearance. |

## E. R03 integration and test contract

- **Enrollment and approval.** The existing registration and status-poll paths use the current device code, ID and certificate thumbprint contract. Approval and revocation remain backend decisions. Device challenges and proof are obtained from `POST /api/auth/device/challenge` and `POST /api/auth/device/login`. A failed proof or ineligible identity returns 401 without a JWT. Malformed body validation and throttling retain their existing HTTP responses. Authenticated SignalR uses the existing device JWT and credential rechecks. Device command authorization remains independent of proof padding.
- **Backend/K04 responsibilities.** Issue and time-limit a bound challenge, validate registered certificate and proof, consume successful challenges atomically, deny unsupported signatures and revocations, and retain safe diagnostics. Own the API regression matrix and dependency remediation evidence.
- **Windows Agent/R03 responsibilities.** Preserve identity storage, certificate keypair and device recovery during upgrade and rollback. Verify wire serialization, protected private-key handling, TLS trust, service recovery/reconnect and physical-PC installation. R03 must confirm the supported agent versions, provisioning/setup compatibility and acceptable cutover/rollback sequence.
- **Conditional PSS migration.** Require policy approval and R03 sign-off before changing wire behavior. Agree on a server-controlled protocol/capability binding, SHA-256 encoding, exact padding parameters and supported key providers. Version and bind the challenge to the selected algorithm and device credential. For migration, establish a trusted supported cohort, verify PSS on both sides, advance enrolled devices through controlled upgrade, and retire legacy support on the approved schedule. Never retry verification with weaker padding for an identity committed to PSS. A prior Agent may be restored only with an explicitly approved backend rollback/recovery path that preserves identity, revocation and replay guarantees.
- **Verification agreement.** Run both supported build combinations on approved physical PCs. Include valid proof, incorrect signature bytes, wrong key/identity, expired and replayed nonce, re-enrollment, revoke/reconnect, unsupported algorithm, and approved upgrade/rollback. Preserve versioned protocol and ACL evidence. Record no private material. Owner review and acceptance are **PENDING**. No external communication or Jira attachment was performed.

## F. API security regression matrix

**Inherited by every row:** Actual result **NOT EXECUTED**. Evidence **PENDING**. Use synthetic identities, inputs and isolated authorized environments. Expected logs exclude tokens, passwords, keys, raw challenge/proof material and sensitive URLs. Denials must have no unauthorized durable mutation. “No event required” denotes no dedicated event asserted by this static review. A behavior contrary to the authorization or confidentiality expectation is a release blocker until corrected or explicitly dispositioned by the owner.

Coverage references indicate source inspected, not executed evidence. **JWT** = `Tests/BackendTests/JwtAndAuthTests.cs`. **Rev** = `Tests/IntegrationTests/HumanJwtRevocationTests.cs`. **Roles** = `Tests/SecurityTests/K04AuthorizationMatrixTests.cs`. **Dev** = `Tests/IntegrationTests/DeviceFlowHttpTests.cs` and `Tests/SecurityTests/SecurityEnforcementTests.cs`. **Branch** = `Tests/IntegrationTests/BranchFoundationMigrationTests.cs` for schema only. **Inbox** = `Tests/BackendTests/NotificationsAndWalletTests.cs`. **Gap** = no equivalent scenario established in reviewed test source.

| ID/category | Endpoint or source, caller and prerequisites | Authorized operation and expected result | Denied operation and expected result | Expected audit/state and coverage |
|---|---|---|---|---|
| H01 Login | `POST /api/auth/login`, `AuthControllers.cs` / `AuthService`; active human, no branch needed | Correct credentials → 200, bearer and profile | Wrong password, unknown account or inactive account → 401 | Safe login success/failure attribution. JWT, Rev. |
| H02 JWT expiry/integrity | `GET /api/auth/me`, `Program.cs`; valid human issuer/audience | Valid unexpired bearer → 200 | Expired beyond skew, malformed bearer, wrong signature, issuer or audience → 401 each | No auth claims returned on deny. JWT. |
| H03 Revocation | `POST /api/auth/logout` then `GET /api/auth/me`; active human | Logout → 204 and revision advances | Reuse logged-out, stale-revision, demoted or reactivated user's old JWT → 401 | `USER_LOGOUT` on committed logout. Rev covers revision changes. Verify logout-specific case. |
| R01 Super administrator | `PUT /api/users/{id}/branches`, `UsersController`; valid target and active branch | SUPER_ADMIN replaces assignments → 200 | ADMIN or STAFF attempts self-grant → 403 | Assignment audit and target revision advance only on change. Roles, Branch schema. |
| R02 Admin operation | `POST /api/sessions/start`, `SessionsController`; valid quote and station in assigned branch | Authorized ADMIN with valid idempotency key → 200 | STAFF → 403 for same start | Session and existing start audit only on success. Roles, Dev. |
| R03 Staff operation | `GET /api/sessions`; assigned STAFF | Read permitted sessions → 200 scoped rows | Call `GET /api/devices/logs/audit` as STAFF → 403 | No dedicated read event required. Roles. |
| R04 User administration | `PUT /api/users/{id}/roles`, `PUT /api/users/{id}/status`; ADMIN assigned all target branches | Modify eligible STAFF target → 200 | Assign SUPER_ADMIN, modify privileged or out-of-scope target → 403; self-demotion/deactivation or last-admin guard → 409 where applicable | Committed change records actor/target. Deny preserves revision and account. Roles, Rev. |
| R05 Bootstrap | API `Program.cs` provisioning CLI; elevated and authorized local operator with fresh target | First initialization succeeds once | Non-elevated run or repeat fails, no additional admin | Success and initialized denial audit when persistence available. Gap. |
| R06 Human/device separation | `GET /api/auth/me`, `POST /api/devices/commands/ack`; validated identities | Human profile and own eligible device ACK accepted | Device on human profile or human on device ACK → 403; cross-device ACK → 403 | Command state unchanged for denial; mismatch audit where applicable. Dev. |
| B01 Branch assignment | `GET /api/reports/summary?branchId=...`, `ReportsController.cs`; scoped ADMIN | Assigned active branch → 200 scoped totals | Unassigned, inactive or forged report branch → 403 | No totals or export content from other branches. Branch schema; runtime gap. |
| B02 Missing scope and resource IDs | `GET /api/sessions/{id}`; scoped human without a valid assignment and separate assigned control | Assigned caller reads authorized persisted resource → 200 | Unassigned caller supplies real session ID → 404 concealment; lists omit rows | No side effects or cross-branch counts. Branch schema; runtime gap. |
| B03 Cross-branch mutation | `POST /api/arena/transfers`, `ArenaActionsService.cs`; existing transferable session | Caller with both affected branches or SUPER_ADMIN transfers → 200 | Caller missing source or destination supplies IDs → 404 concealment; disallowed branch write → 403 where guard is reached | Transfer/audit branch set covers both sides, no partial transfer on deny. Gap. |
| B04 Revoked scope and replay | Assignment replacement plus prior `POST /api/sessions/start` idempotency key; `SessionIdempotencyAttribute.cs` | Same authorized scope replays original result | Old JWT after assignment removal → 401. Fresh reduced-scope token with old key → conflict, no old response body | No duplicated start or unauthorized stored payload. Rev covers stale JWT, scope replay gap. |
| D01 Enrollment/proof | Device challenge then login; approved device, bound credential | Correct PKCS#1 v1.5, SHA-256 proof → 200 and device JWT | Pending/rejected device or absent approval → 401 | Safe device authentication outcome, no raw proof. Dev. |
| D02 Signature and encoding | `POST /api/auth/device/login`; fresh challenge and enrolled certificate | Sign the UTF-8 hex nonce and hex-encode the signature using the padding selected for the device | Bad signature, wrong hash/padding for the selected cohort, malformed certificate/proof, wrong key or thumbprint → 401 where proof validation is reached | Failure event; no token, invalid proof does not consume valid challenge. Dev, expanded PSS cases below. |
| D03 Binding and replay | Device challenge/login, distinct enrolled devices and controlled time | Active matching challenge accepted once | Wrong device code/ID, stale or replaced challenge, reused nonce or second concurrent valid proof → 401 | At most one successful token issuance per consumed challenge. Dev, concurrency gap. |
| D04 Revocation | `POST /api/devices/approvals/{id}/revoke` and device hub/HTTP | Authorized ADMIN revokes eligible target → 200; valid control device reconnects | Revoked identity cannot mint or reuse token → 401 on HTTP and hub rejected or disconnected | Device revocation credited to human actor. Dev. |
| D05 Staged PSS cutover | Existing device challenge/login routes, configured cohort and patched Agent | Assigned PSS identity verifies with PS256. Outside the staged cohort, legacy proof continues while the global switch is off. | Legacy padding for a PSS-selected identity, PSS for a legacy challenge, or an unrecognized server algorithm are rejected | No cross-cohort downgrade; verify preservation of existing identity. Expanded cases below. |
| S01 Human SignalR | `/hubs/agent`; valid human and distinct device controls | Eligible human receives its scoped dashboard snapshot; device receives own protocol traffic | Anonymous fails negotiation/auth; device does not receive human dashboard feed | Denial causes no unauthorized group/data delivery. Rev, Dev. |
| S02 Single/multi-branch routing | `HumanDashboardLifetimeManager.cs`; A-only, B-only, A+B and super users | A event to A and A+B; A+B event to A+B or super once per connection | B-only or incomplete A+B entitlement withheld; global/unknown only super | Persisted event scope stays as captured after a resource moves; no stale delivery. Gap. |
| S03 Revalidation | Hub opened before role/account/branch change, then revoke one scope | Valid unrelated recipient continues | Old connection loses unauthorized delivery and reconnect with stale bearer fails | No leakage after revocation, browser state revalidated. Rev, branch event gap. |
| S04 Inbox authorization | `GET /api/notifications`, `GET /api/notifications/unread-count`; entitled human and mixed branch fixture | Pagination/count includes only own currently permitted records, existing admin-only rules apply | Other recipients, revoked branch, incomplete multi-scope, globals/unknown withheld from scoped caller | No disclosure in title, count, pagination or metadata. Inbox, Roles; branch gap. |
| S05 Inbox mutations | `POST /api/notifications/{id}/read`, `POST /api/notifications/read-all`; mixed fixture | Own visible notification → 200, bulk changes only visible rows | Other-recipient or newly out-of-scope ID → 404, bulk skips same | No unauthorized changes. Inbox, Roles. |
| A01 Audit list | `GET /api/devices/logs/audit`; admin with assigned and other-branch records | Scoped ADMIN sees authorized branch set, SUPER_ADMIN sees permitted global/unknown history | STAFF → 403; filters/search/offset do not expose global, unknown or partial multi-branch records to ADMIN | Branch filter precedes pagination. Roles identifies endpoint gate; branch runtime gap. |
| A02 Attribution | Device approval/revocation, transfer and user status change; known account and test target | Committed action records actor, target, timestamp, scope and applicable result | Unauthorized operation has no success record; covered denied writes record denial | Human, device, system and failed writes differentiated. Dev and Roles, multi-branch audit gap. |
| A03 Server log redaction | Login, device proof and exact hub route; synthetic credential/URL markers | Safe categories and correlation remain available | Raw bearer, password, cookie, key material and sensitive query terms absent from sinks | Inspect API console/file and persisted diagnostics. Gap. |
| A04 Frontend/Agent redaction | Axios/SignalR in both entry points, Agent logging; controlled request failures | Safe status or diagnostic category logged | Raw URL/auth headers, ticket/credential/config and exception bodies absent | Compare synthetic markers with browser, API and Agent sinks. Gap. |
| A05 Outbox diagnostics | `GET /api/reports/notifications`; permitted ADMIN/SUPER_ADMIN and failed outbox item | 200 with safe failure category, preserve success/null and retry metadata | STAFF → 403. Raw exception text from newly failed or seeded historical rows never returned | Historical DB text retained; fresh errors store fixed category. Gap. |
| T01 CORS | Configured HTTPS origin, unapproved origin, API and hub preflight | Allow headers for exact configured origin | Unapproved origin gets no CORS grant; distinguish browser enforcement from HTTP status. Check separate WebSocket Origin behavior in the deployed proxy. | No account change required. Gap. |
| T02 Rate limits | Login, device challenge, and authorized sensitive writes below/above configured budgets | Under budget normal route behavior | Over budget 429 and Retry-After where available; forged forwarded headers do not bypass partition | No successful authentication or secure write on throttled request. Gap. |
| T03 Proxy behavior | Authorized HTTP/WS over deployed HTTPS proxy with trusted deployment settings | Allowed origins and authenticated WebSocket work through intended topology | Untrusted origin and unrelated routes using query bearer denied; forged forwarding cannot enable privilege | Confirm test proxy logs exclude sensitive query values; no production probes. Gap. |

## G. Findings and remediation

- **1107-F01 — high, advisory match.** Backend assets resolve affected Microsoft.Bcl.Cryptography 10.0.2 through IdentityModel Tokens. The project now declares the published fixed patch. Effective remediation and packaged runtime clearance are pending. See Section D.
- **1107-F02 — medium, confirmed static disclosure path.** `NotificationOutboxDispatcher.DispatchPendingAsync` stored raw `Exception.Message` in `notification_outbox.last_error`, outside the Serilog redactor. `ReportsController.GetNotifications` projected this value to authorized API callers. The failure path now stores a fixed diagnostic and the read path maps existing non-null values to fixed diagnostics, preserving historical records and the response shape. No specific historical secret exposure was established. Alert on recurrence or proof of leakage. NOT TESTED.
- **1107-F03 — verification/policy gates.** RSA-PSS approval, scoped delivery under concurrent revocation, proxy/WebSocket Origin behavior and packaged dependency resolution require the checks above. Existing local source did not establish a required PSS cutover or a runtime proxy bypass. Preserve the current protocol pending owner decision.

## H. Exact modified files

| File | Jira reason and compatibility |
|---|---|
| `backend/GamingCafeApi/GamingCafe.Api.csproj` | Requirement 02. Added the fixed backend transitive override. No other package versions changed. Restore/build pending. |
| `backend/GamingCafeApi/BackgroundServices/NotificationOutboxDispatcher.cs` | 1107-F02. Persist fixed failure categories. Retry and dispatch contracts are retained. NOT TESTED. |
| `backend/GamingCafeApi/Controllers/ReportsController.cs` | 1107-F02. Project safe failure diagnostics for present and historical records without changing list shape or branch scope. NOT TESTED. |
| `Documentation/Verification/Task_1107_K04_API_Security_Regression.md` | New consolidated report. Contains the advisory results, R03 handoff and owner matrix. |

## I. Owner-executed verification checklist

- [ ] Restore the backend from approved sources, then confirm the resolved `Microsoft.Bcl.Cryptography` version in the assets graph and re-run the advisory scan. For NuGet, use `dotnet list backend/GamingCafeApi/GamingCafe.Api.csproj package --vulnerable --include-transitive --no-restore` after the authorized restore. For npm use the existing lockfile and the authorized advisory process (OSV querybatch of public coordinates, or approved registry tooling).
- [ ] Inspect deployed/runtime-pack versions for every self-contained deliverable. Build once with the fixed graph and verify packaged `.deps.json` and runtime metadata before release.
- [ ] In the authorized environment, apply the already-required migrations in order if absent: `20261209180000_HumanSecurityRevision`, `20261210120000_BranchEntitlements`, `20261210130000_DashboardEventBranches`. Jira 1107 adds no migration. Provision explicit branch assignments through the existing authorized workflow.
- [ ] Execute Section F's allowed and denied cases; capture sanitized statuses, trace IDs, committed audit evidence and software/environment versions.
- [ ] Have R03 review Section E and confirm supported Agent/setup versions. Verify TLS, identity storage ACLs, enroll/revoke, reconnect, one-use proof, installer upgrade and rollback on authorized physical Windows agent PCs. Add approved PSS scenarios only after the padding decision.
- [ ] Capture synthetic canaries across centralized sinks, proxy logs, browser diagnostics, Agent logs and outbox diagnostics. Attach sanitized results and reconcile any release blocker before acceptance.

## J. GitHub and file protection

Only local read-only Git inspection with optional writes disabled was used. There was no GitHub access, remote repository access, staging, Git write or external communication. The opening staged and untracked inventories were empty. Existing unstaged changes were preserved. The Jira 1103 report, protected tests, release scripts and migration files were not edited by this execution. Advisory network requests contained public package/version coordinates and public advisory identifiers only.

## K. Final status

Static source review and the package-coordinate advisory run completed. The backend pin and diagnostics changes are local. The resolved dependency update, packaged runtime checks, R03 review and application regression remain pending. Automated tests, integration tests, security tests, physical agent PC tests, verification builds, database migrations and deployment were not executed. Security acceptance and release readiness remain pending. Jira 1107 remains open.

**DEVELOPMENT PARTIALLY COMPLETED — BLOCKERS REMAIN**

## L. Owner-approved RSA-PSS follow-up

**RSA-PSS LOCAL DEVELOPMENT COMPLETED — R03 REVIEW AND RUNTIME VERIFICATION PENDING**

The project owner selected Option B in the Jira 1107 follow-up brief. That authorizes local implementation of the migration. **R03 owner approval remains PENDING.** The earlier RSA-PSS assessment and OSV results above remain historical evidence. This follow-up did not repeat the advisory scan or change any dependency declaration. No local development defect remains known after static review. Release remains blocked pending the R03 rollout approval, dependency evidence and authorized regression.

### Contract and compatibility

- Legacy challenges omit `signatureAlgorithm` and accept only RSA PKCS#1 v1.5/SHA-256. During staging, the server issues legacy challenges only to devices outside its configured PSS cohort while global enforcement is disabled.
- PSS-required challenges include `"signatureAlgorithm":"PS256"`. Backend verification and Windows Agent signing use .NET `RSASignaturePadding.Pss` with SHA-256, MGF1/SHA-256, a 32-byte salt and the standard PSS trailer byte `0xBC`. Both sign or verify the UTF-8 bytes of the existing uppercase hex challenge string. The proof remains hex and the certificate remains Base64 DER. The algorithm marker exists only in the challenge response. The client cannot request a different proof algorithm.
- The backend selects the algorithm from an immutable startup policy, keyed by persisted backend device ID, and stores it with the existing device ID, thumbprint, expiry and nonce. Authentication checks the current effective policy and the cached choice, then performs exactly one verification. PSS failure never retries with legacy padding. The existing five-minute expiry and atomic compare-and-remove remain in place.
- The upgraded Windows Agent rejects an unknown marker before signing. Its optional `RequireRsaPss` setting also rejects an omitted marker. The installed Agent can be pinned independently of the server cohort. RSA certificates, existing IDs, protected key storage, certificate generation, TLS certificate validation and re-enrollment remain on their existing paths. Certificate self-signing and the LAN TLS key-pair probe use PKCS#1 v1.5 for separate purposes and were preserved. The pre-existing device simulator and tests retain their legacy signing behavior and can serve as old-client controls. Use the upgraded Windows Agent or a dedicated owner-run cryptographic fixture for positive PSS verification.

### Rollout and rollback for R03

1. Inventory supported Windows versions, installed Agent versions, backend device IDs and existing key storage. Verify network routing sends each challenge/proof pair to the same backend process. Ensure all backend instances use the same startup policy. Verify old Agent enrollment, proof, heartbeat and SignalR on the new API with PSS rollout disabled.
2. Upgrade A/B pilot agents using the existing installer process while retaining their identity and configuration. Configure the backend pilot IDs as `DeviceAuth__RsaPssDeviceIds__0=<backend-device-GUID>` and additional indexed entries. `DeviceAuth__RequireRsaPss` defaults to false. Recycle all participating backend instances together. A legacy-only Agent for a newly assigned ID can still obtain a challenge but its proof receives 401. Upgrade it before assignment; do not treat a 401 as an instruction to retry with weaker padding.
3. Verify pilot proof, revocation and reconnect. Set `"RequireRsaPss": true` in the pilot Agent's protected `%ProgramData%\GamingCafe\agent_config.json` and restart the Agent. Coordinate rollout so pinned Agents always reach a PSS-configured backend. Confirm this setting survives the supported installer upgrade/rollback path. Changing the proof policy applies to new authentications. Previously issued device JWTs continue under existing validity and revocation rules; restart Agents to force fresh proof and account for the configured JWT lifetime when declaring cutover evidence.
4. Expand the PSS cohort only after R03 approval and pilot evidence. Set `DeviceAuth__RequireRsaPss=true` only after all supported agents are ready. Audit the active configuration on every node. Retain PSS policy on already-cut-over identities during rollback. Use a prior **PSS-capable** build with the same policy and retained identity, or hold affected devices out of service while correcting compatibility. Do not route PSS-assigned devices to legacy-only server nodes or clear a device assignment/pin implicitly. A deliberate downgrade requires a separate approved security change, outside this implementation.

**Owner-ready R03 message:** “The project owner approved local PS256 development. The backend selects the proof algorithm using server-side device assignments, and the upgraded Agent supports PS256 with its existing identity. Please review the staged enrollment and upgrade contract, confirm supported Agent/Windows versions and the rollback plan, and run the pilot matrix using existing certificates. Return versioned, sanitized evidence for successful proof, legacy and downgrade rejection, revocation, and reconnect before rollout approval.” Prepared here only. No message was sent and no R03 Jira record was edited.

### Additional regression cases for D02 and D05

Every row uses a synthetic authorized test environment and fresh device challenges unless otherwise indicated. Paths are `POST /api/auth/device/challenge` and `POST /api/auth/device/login`. The backend fixture must include an approved device with an existing active RSA credential and an explicitly assigned PSS pilot ID where specified. For all rows, actual result **NOT EXECUTED**, evidence **PENDING**, and expected logs retain safe outcome categories without exposing raw proof, nonce, token, or key material. A deviation in proof isolation, downgrade or replay is a release blocker.

| Case | Authorized control | Denied operation and expected result |
|---|---|---|
| PSS-01 Valid proof and certificate continuity | Existing enrolled certificate with matching private key signs PS256. Login 200, same identity, reconnect and heartbeat work. | Wrong device ID/code, different credential or wrong key never authenticates as the enrolled device. Login 401. |
| PSS-02 Invalid signature and parameters | SHA-256, MGF1/SHA-256 and 32-byte salt verify with the existing hex encodings. | Modified signature, SHA-384, nonmatching MGF or salt length, PKCS#1 v1.5 on PSS cohort, or changed nonce receive 401. |
| PSS-03 Expiry, replay and races | Fresh matching challenge succeeds once. | Expired, replaced or consumed challenges receive 401; two valid racing submissions yield at most one issued token. |
| PSS-04 Revocation | Active control device authenticates on HTTP and SignalR. | Revoke between challenge and proof. Login 401. Previously issued device JWT is rejected or its hub connection is revoked by existing controls. |
| PSS-05 Agent compatibility | New Agent accepts PS256. Legacy Agent still authenticates outside the enabled PSS cohort. | Legacy Agent cannot authenticate in the PSS cohort. A PSS-pinned Agent refuses an omitted marker and all upgraded Agents refuse unrecognized markers before posting a proof. |
| PSS-06 Downgrade and configuration | PSS cohort continues through approved rollout and PSS-capable rollback with the same policy. | Alter or strip the response marker and submit legacy proof for PSS-selected challenge; server still returns 401. A client-supplied algorithm in login cannot select padding. Invalidate an outstanding pre-cutover challenge and obtain a new one. |

### Dependency follow-through — owner commands for later execution

Prior scan evidence still shows CVE-2026-128145 / GHSA-jhxf-6qff-p2jg affecting the resolved 10.0.2 package, with 10.0.16 published and declared in the API project. This follow-up preserved the pin and the safe diagnostic write/read changes. The old resolved graph and existing release binaries cannot demonstrate remediation. No additional dependency change was identified. From the repo root, in the authorized build environment:

```powershell
$apiProject = 'backend/GamingCafeApi/GamingCafe.Api.csproj'
dotnet --version
dotnet --list-runtimes
dotnet restore $apiProject
dotnet list $apiProject package --include-transitive --no-restore
dotnet list $apiProject package --vulnerable --include-transitive --no-restore
$assets = Get-Content 'backend/GamingCafeApi/obj/project.assets.json' -Raw | ConvertFrom-Json
$resolved = @($assets.libraries.PSObject.Properties.Name | Where-Object { $_ -like 'Microsoft.Bcl.Cryptography/*' })
if ($resolved.Count -ne 1 -or [version]($resolved[0].Split('/')[1]) -lt [version]'10.0.16') {
    throw "Microsoft.Bcl.Cryptography is missing or still affected: $resolved"
}
dotnet build $apiProject -c Release --no-restore
$release = Join-Path $PWD ("Release/Jira1107-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
& ./Deployment/Scripts/Build-ProductionRelease.ps1 -OutputDirectory $release
Get-ChildItem $release -Recurse -Include '*.runtimeconfig.json','*.deps.json' |
    Select-String -Pattern 'Microsoft.NETCore.App|Microsoft.WindowsDesktop.App|Microsoft.AspNetCore.App|Microsoft.Bcl.Cryptography'
Get-ChildItem $release -Recurse -Filter coreclr.dll |
    Select-Object FullName,@{Name='RuntimeProductVersion';Expression={$_.VersionInfo.ProductVersion}}
```

Check all versions on the actual ship artifacts, not just the host runtime. For single-file Agent, Setup or migration bundles that do not expose loose runtime files, retain the matching controlled publish/bundle runtime-pack inputs and inspect the bundle with the approved release tool before attesting to the embedded version. Any applicable .NET 10 runtime or separately shipped affected package must be 10.0.16 or a later fixed release. Repeat OSV queries on the resulting public coordinates for npm and NuGet when revalidating the full release. Capture restored version output, advisory output and artifact/embedded runtime evidence. Keep the release gate open until evidence confirms remediation. Risk acceptance remains **PENDING**.

### Exact files changed in this follow-up

| Repository path | Change |
|---|---|
| `backend/GamingCafeApi/Authentication/DeviceProofPolicy.cs` | New startup policy for per-device and global PSS enforcement. |
| `backend/GamingCafeApi/Program.cs` | Registers the fixed-at-startup proof policy. |
| `backend/GamingCafeApi/Services/Services.cs` | Binds the server-selected proof algorithm to each challenge and verifies without fallback. |
| `client/GamingCafeClientShared/DTOs/SharedDtos.cs` | Adds the optional PS256 response marker while preserving legacy response shape. |
| `client/GamingCafeClientAgent/Security/DeviceIdentity.cs` | Adds PSS signing through the existing loaded RSA key path. |
| `client/GamingCafeClientAgent/Configuration/AgentConfig.cs` | Adds the optional Agent-side PSS requirement. |
| `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs` | Honors the marker and pin, rejects unsupported modes and reports safe signing failures. |
| `Documentation/Verification/Task_1107_K04_API_Security_Regression.md` | Adds the approved contract, owner handoff, matrix extension and verification commands. |

**LOCAL DEVELOPMENT AND SECURITY REGRESSION PREPARATION COMPLETED — EXTERNAL APPROVAL AND VERIFICATION PENDING**

No dependency restore, verification builds, API regression, physical agent PC tests, migrations, services or deployment were executed. Existing user changes, Jira 1103 controls and its report, tests, dependency declarations and migrations were preserved. Git inspection was local and read-only with optional writes disabled. GitHub and remote repositories were not accessed. No Git writes occurred. R03 approval and security acceptance are pending. Production readiness is not verified. Jira remains open.
