# Jira 1103 — K04 security verification

GCMS · Highest priority · Due 8 December 2026 · Assignee `karthik.vpjntech`

**Task 1103 is partially completed.** Runtime evidence supports sampled role checks, JWT rejection, bootstrap, device authorization, CORS, and rate limiting. The captured console and file logs contained zero tested canary occurrences. Full authorization, audit and redaction acceptance still requires owner decisions and integrated evidence.

## Scope and repository

Verification used synthetic data and a temporary source snapshot. The repository opened on `Dev-kar` at `c17968bc407fe91d47231a04a7173c47e2f90e5a` with an empty index. The opening unstaged changes were `Program.cs`, `GamingCafe.Api.csproj`, `SessionCompletionLockDispatcher.cs`, `AdminSessionSnapshotTests.cs` and `SessionCompletionLockTests.cs`. The K02 correction report and Task 8 report were already untracked. Verification includes the opening Program and project changes. This report is the only Task 1103 repository deliverable.

The installed SDK reported .NET 10.0.404 and the PostgreSQL executable reported 17.11. The project declares ASP.NET Core JWT Bearer and Microsoft ASP.NET Core OpenAPI 10.0.15, Scalar.AspNetCore 3.4.3, EF Core and Npgsql EF provider 10.0.0, BCrypt.Net-Next 4.0.3, Serilog.AspNetCore 8.0.3, and console/file sinks 5.0.1/5.0.0. The resolved package versions and actual connected server are recorded with the runtime evidence below. The solution includes Kestrel, SignalR, React, the Windows Agent and WPF LockScreen.

## Security architecture and endpoint policy

Review artifacts are relative to the temporary verification directory. The endpoint metadata export records route, methods, anonymous metadata, declared roles/policies and limiter metadata individually. Controller authorization and in-method checks still determine the effective boundary. An entry in this inventory establishes a declaration. The runtime section identifies the cases actually exercised.

| Route family | Declared or implemented boundary | Resource, scope, audit and sensitive data considerations |
|---|---|---|
| `POST /api/auth/login` | Anonymous, `AuthPolicy`; `AuthController.Login` calls `AuthService.LoginUserAsync`. | Active user check at login. Password and returned access token are sensitive. The current controller has no refresh/logout operation. |
| `GET /api/auth/me` | Any authenticated principal. | Response projects identity claims, including role and permission. Device access deserves contract review if a human-only profile is intended. |
| `GET/POST /api/users`, `PUT /api/users/{id}/status`, roles and permissions | `SUPER_ADMIN` or `ADMIN` on the user and authorization catalog controllers. | `UsersController.Create` binds requested existing roles and `UpdateStatus` updates the selected user. Neither method shows a separate target hierarchy or branch predicate, or an audit write. User credential input and role assignments need focused owner review. |
| `POST /api/auth/device/challenge`, `POST /api/auth/device/login`, device registration | Anonymous enrollment or proof entry, `AuthPolicy` where declared. | `AuthService.CreateDeviceChallengeAsync` and `AuthenticateDeviceAsync` validate enrollment, credential and proof. Challenge, credential material and issued JWT need redaction. Enrollment transitions have audit/security events. |
| Device reads, approvals, rejection, credential and maintenance operations | Read and administrative actions have separate role metadata in `DeviceControllers.cs`; some maintenance operations restrict to `SUPER_ADMIN`. | ID, certificate thumbprint, enrollment revision, credential status and maintenance checks are operation-specific. Review same-device and branch predicates per action. |
| Session actions, Arena transfer, billing and invoices | `SessionsController`, `ArenaActionsController` and `BillingController` declare human roles, with additional method restrictions. | Verify record ownership, branch isolation and denied ledger writes per operation. Session, invoice, payment and customer data require minimal logging. |
| Remote command submission/history and device result | Admin submission, human-role history and Device-role acknowledgement in `DeviceControllers.cs`. | Device result checks role, claim ID and credential. Command/audit records contain actor and target. `CommandAuthorizationAuditHandler` records selected authorization denials. |
| Settings, audit and security event reads, health | Per-action role metadata in the business, settings and device controllers. Health is a separate availability surface. | Configuration secrets and audit contents are sensitive. Metadata review alone does not establish branch filtering or safe health payloads. |
| `/hubs/agent` | `AgentHub` and JWT middleware distinguish human and device identities. Hub endpoint enables close on auth expiry. | Device authorization and observed epoch participate in routing. `access_token` is read from a SignalR query. Group lifecycle and active-connection revocation require runtime coverage. |
| `/openapi/v1.json`, `/scalar/v1` | Mapped in Development. JWT Bearer scheme and operation transformer in `Program.cs`. | The fallback excludes documentation prefixes. Documentation permission metadata and runtime authorization require separate verification. |

`Program.cs` validates JWT signature, issuer and audience and sets 30 seconds of skew. Its token-validation callback rechecks device enrollment/credential state. The visible human-token branch returns without reloading user status or roles. The same file requires configured HTTPS-only production Kestrel endpoints and TLS 1.2/1.3, exact configured HTTPS CORS origins in production, and a 30-request one-minute `AuthPolicy` partitioned by `RemoteIpAddress`. The first-admin CLI requires elevated interactive Windows input and verified PostgreSQL TLS. `FirstAdminProvisioner.ProvisionAsync` uses a PostgreSQL advisory transaction lock, BCrypt and a durable initialization marker.

## Findings and owner review

| Finding | Severity and Jira requirement | Evidence and impact | Proposed correction and retest |
|---|---|---|---|
| K04-F01 human token lifetime after account changes | High candidate, role/deactivation/JWT | Source review of `Program.cs` token validation, `UsersController.UpdateStatus` and `JwtTokenService.GenerateUserToken` shows login-time human role claims and no per-request human activation check in the JWT event. Existing token enforcement and live human hub behavior remain unverified. | Authentication/RBAC owner and Project Head confirm revocation requirements. Review a server-side current-account/authorization check and equivalent hub behavior. Retest access following approved deactivation and role change. Approval required before implementation. |
| K04-F02 administrative role grant and target hierarchy | High candidate, permissions and role escalation | `UsersController.Create` resolves requested role codes from the database under the class-level human Admin policy. `UpdateStatus` selects by user ID. Source shows no explicit grant ceiling or protected-account guard in those paths. Approved hierarchy and branch policy require confirmation. | Authentication/RBAC owner and Project Head define role grant and target restrictions. Retest role creation/target rules and absence of denied side effects. Source changes require approval. |
| K04-F03 user administration audit coverage | Medium candidate, audit integrity | No audit persistence call is visible in `UsersController.Create` or `UpdateStatus`. Coverage from surrounding middleware or other audit paths has not been established for these exact actions. | Authentication/audit and database owners review actor/target/result logging and transaction requirements. Verify generated events and rollback behavior with synthetic records before acceptance. |
| K04-F04 frontend diagnostic exposure | Medium candidate, sensitive logging | Axios request interceptor sets the Authorization header in `src/services/api.ts`. `UsersPage.tsx` and `SettingsPage.tsx` log whole error objects. Browser runtime evidence is pending. | Frontend owner review. Extract a safe error category, status and correlation ID for diagnostic sites, then scan browser output with synthetic canaries. No frontend change in this increment. |
| K04-F05 request logging control coverage | Open, sensitive logging | `Program.cs` suppresses normal hosting request-start diagnostics and configures console and rolling file sinks. This addresses one query-string emission path. Other providers, exceptional paths, audit payloads and browser output require separate evidence. | Backend logging, audit and frontend owners review sinks and test exceptional paths. Correct any confirmed leak under separate approval. |

Responsibility is assigned by module surface, pending owner confirmation. Git history for authentication controllers includes `f616de0`, LAN TLS `55d29fe`, frontend user diagnostics `2ff0bff` and bootstrap `d85a30d`. Commit authorship alone does not establish current ownership. K01/R01 coordinate device identity, R02 coordinates kiosk integration, K03 coordinates command authorization, and security/test infrastructure owners coordinate Windows TLS fixtures. Project Head/Technical Lead review remains pending.

## Sensitive data and logging inventory

| Surface | Sensitive inputs or outputs | Verification boundary |
|---|---|---|
| JWT middleware, HTTP hosting diagnostics and SignalR | Authorization header, complete access token, cookies, query values, SignalR `access_token` | Request-start diagnostic filtering is configured. The temporary canary probe covers representative rejected and authorized request paths. WSS upgrades, cookies and proxy logs require separate review. |
| Auth and bootstrap | User passwords, bootstrap password, returned token, refresh material if implemented | Login and direct bootstrap are exercised with synthetic password markers. The interactive CLI, credential prompts and production bootstrap output require dedicated verification. |
| Enrollment and command diagnostics | Device credential/thumbprint, challenge, proof/signature, enrollment secret and command/audit details | Use scoped canaries for a rejected proof request. Accepted enrollment secrets and persisted audit fields require a separate scan. |
| EF Core, configuration and startup | Connection-string credentials, signing keys, database values, TLS private material | No `EnableSensitiveDataLogging` call was found in the reviewed backend source. Source review of startup errors and configured filtering is distinct from a complete exception or startup canary run. |
| Exception and audit paths | Exception message and structure, correlation and actor/target metadata, request/response bodies | `ExceptionHandlingMiddleware.InvokeAsync` logs the exception object and a correlation ID. Synthetic exception, audit persistence and complete structured-property coverage remain pending. |
| Documentation and browser | Examples, generated schema, browser error objects, headers and UI session storage | Development documentation availability and selected metadata have runtime probes. Browser, optional sharing/AI/proxy flows and external diagnostics require frontend-owner verification. |

The safe retained diagnostics are HTTP method and status, route, elapsed time, correlation ID, authorized actor/target identifiers and sanitized error category. Frontend handoff for manual review is to reproduce a rejected synthetic request on the Users or Settings page, check whether the logged Axios error serializes request configuration, and replace whole-object logging if credential or request fields are captured. Expected output is a safe category/status with no headers, tokens, password fields or sensitive URL values.

## Fresh isolated runtime evidence

The local ASP.NET Core runtime is 10.0.15. Restore resolved Microsoft.OpenApi 2.13.0, Npgsql 10.0.0, Serilog core 3.1.1 and the direct packages listed above. Restore used the installed package cache and disabled package audit for that build-only invocation. Dependency vulnerability auditing was outside the verified results.

The disposable cluster was PostgreSQL 17.11 on `127.0.0.1:65402`. Before migration, startup and test use, the runner queried actual database name, address, port, role, PostgreSQL version, ownership and cluster data directory. The dedicated cluster administrator provisioned test targets. The test connection and expected database were explicit. Existing migrations ran with the isolated-only guard before the development hosts connected. The integration guard rejected primary targets by design and connection identity checks were exercised for the disposable targets. Production startup refused the disposable server's unverified database TLS configuration. The production check preserved the guard and did not reach its documentation or plaintext HTTP assertions.

The temporary `WebApplicationFactory` probe exercised the real development authentication, authorization, CORS, routing, rate limiter and logger. Hosted workers were omitted in the focused probe to isolate request evidence. Existing regression tests exercised their own application hosts. TestServer used in-process HTTP semantics and did not establish real Kestrel HTTPS or WSS.

The Development probe passed again using `gcms_1103_probe_runtime` on a fresh restored target. SQL confirmed the role had no superuser, database creation, role creation or replication rights. The role had the test database's connection, schema usage and application table/sequence privileges only. The suite-wide provisioning/fixture cases used the disposable cluster owner. The first restricted attempt hit a temporary Serilog file-sharing conflict while the broader test host was still running. The serial restricted rerun passed and repeated all 18 marker-by-sink comparisons with zero matches.

| Runtime check | Observation |
|---|---|
| Selected endpoint RBAC | `GET /api/users` returned 401 for anonymous and malformed credentials, 200 for synthetic signed SUPER_ADMIN and ADMIN principals, and 403 for STAFF. A validly shaped STAFF user-create request returned 403 and the target row was absent. This verifies the sampled endpoint and denied write. |
| JWT validation | Expired, future not-before, wrong issuer, wrong audience, wrong signature, and unsigned synthetic tokens returned 401. No runtime claim about every unsupported algorithm, missing claims combination or access revocation was made. |
| Inactive user and bootstrap | An inactive seeded user could not log in (401). Direct provisioner use on an empty migrated database created a credential that passed BCrypt verification and differed from plaintext. Repeated initialization and unauthorized local-operator mode rejected. The provisioned user could log in (200). |
| Device and hub rejection | A rejected proof request returned 401. A malformed synthetic SignalR query bearer failed negotiation with 401. This covers refusal paths, with real WSS and expiry-driven connection closure still separate. |
| CORS | Approved origin preflight returned 204 with allow-origin and allow-credentials. Lookalike and null origins returned 204 with neither header. Runtime origin rejection refers to browser permission headers. |
| Rate limit | Thirty requests shared the test connection partition. The four earlier authentication/enrollment requests and 26 subsequent empty login requests were processed. The next five returned 429. The sampled 429 responses had no Retry-After header. |
| OpenAPI and Scalar | Development JSON and UI returned 200. Bearer scheme appeared, the protected users GET and device acknowledgement declared security, and the anonymous login did not. Bearer metadata alone does not distinguish a device from a human role. The generated metadata inventory contained 128 route entries. |

### Sanitized canary results

Seven sensitive categories were represented by nine synthetic markers. Authorization header input, complete valid JWT, generic query, hub query, password, device thumbprint and device proof were represented. Password and proof each used two markers. Console capture and rolling Serilog file output both contained application diagnostics. Scanning exact, URL-encoded and JSON-escaped forms found **0 occurrences** across the two sinks. Request statuses included 200, 401 and 403, and the limiter also produced 429. The capture did not cover real WSS, persisted audit payload scanning, connection-string credentials, raw structured properties, exceptions with sensitive input, or browser diagnostics. Sensitive-logging acceptance remains open.

## K04 scenario traceability

Each PASS is limited to the stated test and scope. Source-only concerns appear as NOT RUN or BLOCKED for runtime acceptance.

| IDs | Result | Evidence or remaining dependency |
|---|---|---|
| 001–005 | PASS | Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. |
| 006–008 | PASS | SUPER_ADMIN/ADMIN read and STAFF denial on Users. Existing HTTP lifecycle suite extends coverage for supported human roles. |
| 009 | BLOCKED | Approved Admin grant ceiling and protected-target hierarchy pending Project Head/RBAC review. K04-F02 is a source finding. |
| 010–011 | NOT RUN | Self-role change and downgraded existing-token behavior. K04-F01 identifies the missing human-state recheck in the reviewed path. |
| 012 | PASS | Seeded inactive user login returned 401. |
| 013 | NOT RUN | Existing-token revocation following deactivation and reactivation. |
| 014–016 | NOT APPLICABLE | Current `AuthController` exposes no refresh/logout endpoint. Confirm intended functionality with the authentication owner. |
| 017 | PASS | Direct PostgreSQL provisioner created and hashed one administrator. |
| 018 | PASS | Two simultaneous provisioner calls on separate contexts produced one winner and one persisted user. Repeat provisioning also rejected. |
| 019 | PASS | Synthetic bootstrap password differed from persisted hash and had zero console/file matches in the direct-service fixture. Interactive CLI remains separate. |
| 020 | PASS | `Security_UnapprovedDeviceLogin_IsStrictlyDenied` exercises pending device rejection. |
| 021 | BLOCKED | Approved challenge and JWT/heartbeat subset are covered by existing tests. Complete approved challenge-response HTTP flow depends on Agent-dependent tests. |
| 022 | NOT RUN | Direct rejected-device authentication. Existing unit tests cover rejected registration and revoked credential state. |
| 023–024 | PASS | `Security_RevokedCredentials_CannotAuthenticate` and `Security_DeviceCannotImpersonateAnotherDevice` in service-level synthetic tests. |
| 025 | PASS | `RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` rejected mismatched device identity and stale heartbeat sequence in the SignalR test host. |
| 026–027 | PASS | `AgentHub_AcknowledgeCommand_RejectsCrossDeviceAndRevokedDevice`, `Security_DeviceToken_DoesNotHaveAdminClaims`, and scoped identity checks. This is sampled human/device separation. |
| 028 | BLOCKED | Consumed-challenge replay integration lives in the Agent-dependent `IntegrationWorkflowTests`. The nonce freshness unit test compares two random outputs only. |
| 029–030 | NOT RUN | Timed challenge expiry and concurrent consumption. Credential expiry and source `TryRemove` are distinct evidence. |
| 031 | PASS | `Security_ExpiredCredentials_AreRejected_And_ControlledReEnrollment_Succeeds` verifies old credential refusal and new challenge issuance under the supported re-enrollment path. |
| 032 | PASS | `RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` verifies simulated Admin/device audience separation for a device-status event and authenticated device reconnect. Arbitrary group admission and real WSS remain separate. |
| 033–037 | PASS | JWT/header, password, rejected proof credential, generic query and hub query canaries. Two captured sinks, zero matches. Coverage is limited to the exercised requests. |
| 038–040 | NOT RUN | Sensitive exception payload, connection credential and persisted audit canary coverage. |
| 041–044 | PASS | Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. |
| 045 | PASS | `AuthPolicy` returned 429 after its bounded threshold. No Retry-After observed. |
| 046–047 | PASS | A separate TestServer probe allowed the first 30 same-partition requests, rejected the 31st with 429, returned 400 from a different synthetic peer, and returned 400 from the original peer after the configured window. Production proxy behavior remains unverified. |
| 048–050 | PASS | `ConcurrentApprovalAndRejectionCommitExactlyOneTransition` verified authenticated actor ID, target device ID and exactly one success outcome. The revocation case checked accepted heartbeat timestamps against the revocation audit. Login, bootstrap and user-role audit matrices remain incomplete. |
| 051 | NOT RUN | Authenticated cross-branch resource boundary. Schema and branch foundation tests only establish persistence behavior. |
| 052 | PASS | Development docs/UI, JWT scheme, sampled protected, anonymous and Device endpoint metadata. |
| 053–054 | BLOCKED | Production TestServer refused unverified PostgreSQL TLS. Three existing TLS cases failed during Windows PKCS#12 fixture import, before handshake and ACL assertions. Source HTTPS gates are documented above. |
| 055 | NOT RUN | Connection expiry and revocation combined requirement. Existing device revocation evidence is separate from expiry-driven closure and live human role changes. |
| 056 | BLOCKED | Frontend source locations identified. Browser runtime and frontend-owner validation pending. |
| 057–058 | PASS | `CommandAcknowledgement_PreservesExpiredStatus`, existing command deadline tests and completion success duplicate/rollback tests cover bounded backend result replay. Agent execution/reconnect coverage remains blocked. |
| 059 | PASS | STAFF user-create denial and absent target row; existing integration coverage supplies additional scoped checks. |
| 060 | FAIL | Backend, security and independent PostgreSQL regression have unresolved failures. Full solution and Agent-dependent cases are blocked. |

## Builds, suites and known blockers

| Execution | Fresh result | Historical comparison |
|---|---|---|
| Backend API Debug / Release | Both passed, zero warnings/errors | Same build result as K02. |
| Backend unit | 126 executed, 124 passed, 2 failed, zero skipped | Both match the known ordinary-command `ACKNOWLEDGED` expectations. |
| Security | 16 executed, 13 passed, 3 failed, zero skipped | Same three Windows PKCS#12 failures before TLS/ACL assertions. |
| Independently buildable PostgreSQL | 63 executed, 62 passed, 1 failed, zero skipped, 5m15s | Matches the final K02 result. The station workflow returned HTTP 500 during closeout. PostgreSQL constraint, device lifecycle/audit, session, billing and acknowledgement regression cases ran in this suite. |
| First temporary probe execution | 2 executed, 1 passed, 1 blocked at Production startup | Development probe passed. The runner records the Production case as a failed test because the app enforced verified TLS for PostgreSQL before assertions could run. |
| Additional bootstrap/rate probe | 1 executed, 1 passed | Separate PostgreSQL contexts and an actual elapsed rate window. First 30 accepted by the limiter, 31st rejected, independent synthetic peer and post-window recovery confirmed. |
| Restricted Development probe | Initial attempt hit temporary file-lock error, fresh serial rerun 1 passed | HTTP results and zero canary matches reproduced under the scoped runtime role. |
| Full solution Debug | Four CS0103 errors, zero warnings | `AgentWorkerService.cs` at 433:17, 437:88, 439:13 and 440:47. Same R01-owned build blocker. |

Exact backend failures are `JwtAndAuthTests.AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules` and `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers`. Exact security failures are the `TlsCertificateValidationTests` methods `ActualHttpsConnections_EnforceTrustedCa_IpSan_Hostname_Expiry_Eku_And_Rotation`, `EphemeralLanCertificates_RejectExpiredAndMismatchedHostnames_AndRequireServerAuthEku` and `PrivateKeyStorage_EnforcesRestrictedAcl_And_PreservesRsaKeyAccess`. The PostgreSQL failure is `StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign`. The fixtures and application source were preserved. R01, K03, security/runner, and station integration/database owners retain the respective blockers.

The independent assembly was built in the temporary source copy using the same explicit exclusions as K02. The **87 compile-blocked integration cases** comprise 63 in `DeviceFlowHttpTests.cs`, 2 in `IntegrationWorkflowTests.cs`, 6 in `ObservedLockRecoveryTests.cs`, and 16 in `PostgreSqlIntegrationTests.cs`. The original integration project could not compile with the Agent dependency. The isolated harness did not alter these files or suppress a failing executable test.

## Jira acceptance and owner handoff

| Acceptance criterion | Evidence | Result and owner |
|---|---|---|
| Record permission and identity checks in an authorized test environment | PostgreSQL/TestServer role responses, denied-write check, JWT rejection, simulated heartbeat/revocation, cross-device result checks and audit identity tests. | Partial. Authentication/RBAC, K01, R01, K03 and integration owners need to close human revocation, full endpoint/branch policy, and Agent-dependent coverage. |
| Confirm sensitive values are excluded from collected logs | Nine synthetic canaries, seven categories and two captured sinks. Zero matches across exact and encoded representations. | Partial. Backend logging/security, database/audit and frontend owners need test coverage for sensitive exceptions, structured/audit data, browser output and TLS/WSS query paths. |

First review the potential role hierarchy and human token revocation defects with the authentication owner and Project Head. Reverify using the approved policies. Re-run the security matrix when R01 restores the full build, integration owners repair the station fixture, and security infrastructure can supply verified PostgreSQL TLS and run the Windows certificate fixtures. Obtain explicit approval before any repair, redaction change or production policy change.

**Suggested Jira comment for manual submission**

> K04 verified selected HTTP role and device checks, JWT rejection, first-admin bootstrap, exact-origin CORS, rate limiting and Development OpenAPI/Scalar behavior against disposable PostgreSQL. Nine synthetic canaries produced zero matches in the captured console and file sinks. The full security gate remains open for human role/revocation review, audit and frontend logging evidence, the Agent build and verified TLS/WSS integration. Please review the attached findings before approving repairs or acceptance.

**Project Head and Technical Lead decision:** Pending. No owner approval was inferred, and Jira was left unchanged.

To reproduce the verified portions, archive the reviewed source into a disposable workspace, build the API in Debug and Release, verify PostgreSQL target identity and apply the existing migrations with the isolated-only guard. Run the backend and security projects, then the independently buildable integration project. In a separate fresh application target, execute the sampled request table with a new signing key and synthetic accounts. For logging, run one host per log directory and scan exact/encoded markers before disposing of the raw logs. Exercise two independent provisioning contexts and two simulated remote peer partitions for the concurrent bootstrap and limiter checks. Preserve the Production TLS requirement in any follow-up environment.

## Closing integrity and cleanup

The 60 mapped scenarios total **39 PASS**, **1 FAIL**, **6 BLOCKED**, **11 NOT RUN**, and **3 NOT APPLICABLE**. The closing SHA-256 comparison matched all **588 opening files**, including **195 protected files** and both pre-existing untracked reports. HEAD and the empty index were preserved. Both Git diff checks passed. The verified disposable PostgreSQL cluster was stopped and removed along with temporary build files, harness files and raw logs. This report preserves the sanitized results. No primary database was contacted or changed.

<details>
<summary>Development route and authorization metadata (128 entries)</summary>

Methods marked “unspecified” reflect endpoint metadata, typically generated hub or fallback endpoints. “None declared” means no authorization metadata was returned for that endpoint. Resource, audit and exposure context is in the architecture table above.

| Route | HTTP methods | Authorization metadata | Rate policy |
|---|---|---|---|
| /{*path:nonfile} | Unspecified | None declared | None declared |
| /hubs/agent | Unspecified | Authenticated | None declared |
| /hubs/agent/negotiate | Unspecified | Authenticated | None declared |
| /openapi/{documentName}.json | GET | None declared | None declared |
| /scalar/{documentName?} | GET | None declared | None declared |
| /scalar/favicon.svg | GET | AllowAnonymous | None declared |
| /scalar/scalar.aspnetcore.js | GET | AllowAnonymous | None declared |
| /scalar/scalar.js | GET | AllowAnonymous | None declared |
| /api/arena/messages | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/arena/messages | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/arena/transfers | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/arena/transfers | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/auth/device/challenge | POST | None declared | AuthPolicy |
| /api/auth/device/login | POST | None declared | AuthPolicy |
| /api/auth/login | POST | None declared | AuthPolicy |
| /api/auth/me | GET | Authenticated | None declared |
| /api/billing/invoices | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/billing/invoices/{id:guid} | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/billing/invoices/{id:guid}/cash-confirmations | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/billing/invoices/{id:guid}/cash-refunds | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/billing/invoices/{id:guid}/payment-failures | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/billing/invoices/{invoiceId:guid}/apply-offer | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/bookings | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/bookings | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/bookings/{id:guid}/cancel | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/bookings/{id:guid}/confirm | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/bookings/{id:guid}/convert-session | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/cash-drawer/current | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/cash-drawer/shifts | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/cash-drawer/shifts/{id:guid}/close | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/cash-drawer/shifts/{id:guid}/movements | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/cash-drawer/shifts/open | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/customers | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/customers | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/customers/{id:guid} | PUT | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/customers/{id:guid}/sessions | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/dashboard | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/dashboard/session-payments | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/devices | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/devices/{id:guid} | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/devices/{id:guid}/display-name | PATCH | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/devices/{id:guid}/maintenance | PATCH | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/devices/approvals/{id:guid}/approve | POST | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/devices/approvals/{id:guid}/reject | POST | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/devices/approvals/{id:guid}/revoke | POST | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/devices/approvals/pending | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/devices/commands/{deviceId:guid} | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/devices/commands/ack | POST | Roles Device | None declared |
| /api/devices/commands/dispatch | POST | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/devices/commands/dispatch-bulk | POST | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/devices/credentials/{deviceId:guid} | GET | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/devices/logs/agent/{deviceId:guid} | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/devices/logs/audit | GET | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/devices/logs/security | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/devices/register | POST | None declared | AuthPolicy |
| /api/devices/status/poll | GET | None declared | None declared |
| /api/expenses | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/expenses | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/expenses/{id:guid}/reverse | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/expenses/categories | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/expenses/categories | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/games | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/games | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/games/{id:guid} | PUT | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/health | GET | None declared | None declared |
| /api/health/ready | GET | None declared | None declared |
| /api/layouts | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/layouts | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/layouts/{id:guid} | DELETE | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/layouts/{id:guid} | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/layouts/{id:guid} | PUT | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/layouts/{id:guid}/available-devices | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/layouts/{id:guid}/stations | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/layouts/{id:guid}/stations/{stationId:guid} | DELETE | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/layouts/{id:guid}/stations/{stationId:guid} | PUT | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/layouts/{id:guid}/stations/{stationId:guid}/device | DELETE | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/layouts/{id:guid}/stations/{stationId:guid}/device | PUT | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/layouts/{id:guid}/status | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/offers | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/offers | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/offers/{id:guid}/active | PATCH | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/permissions | GET | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/pos/categories | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/pos/categories | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/pos/orders | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/pos/orders | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/pos/orders/{id:guid}/cancel | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/pos/products | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/pos/products | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/pos/products/{id:guid} | PUT | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/pos/stock-movements | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/reports/export/sessions.csv | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/reports/notifications | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/reports/summary | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/roles | GET | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/sessions | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/{id:guid} | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/{id:guid}/cancel | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/sessions/{id:guid}/discount | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/sessions/{id:guid}/end | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/{id:guid}/events | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/{id:guid}/extend | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/{id:guid}/extension-requests | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/{id:guid}/pause | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/{id:guid}/resume | POST | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/active | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/calculate-price | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/device/{deviceId:guid}/active | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/extension-requests/{requestId:guid}/review | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/sessions/extension-requests/pending | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/packages | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/rates | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/sessions/start | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/settings | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/settings/{key} | PUT | Roles SUPER_ADMIN | None declared |
| /api/stations | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/stations | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/stations/{id:guid}/device | PUT | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/stations/{id:guid}/type | PATCH | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/tournaments | GET | Roles SUPER_ADMIN,ADMIN,STAFF | None declared |
| /api/tournaments | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/tournaments/{id:guid}/participants | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/tournaments/{id:guid}/participants/{participantId:guid} | DELETE | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/tournaments/{id:guid}/results | POST | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/tournaments/{id:guid}/status | PATCH | Roles SUPER_ADMIN,ADMIN,STAFF; Roles SUPER_ADMIN,ADMIN | None declared |
| /api/users | GET | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/users | POST | Roles SUPER_ADMIN,ADMIN | None declared |
| /api/users/{id:guid}/status | PUT | Roles SUPER_ADMIN,ADMIN | None declared |

</details>

## Phase 2 — Targeted security runtime verification

### Opening state and scope

`Dev-kar` opened at `c17968bc407fe91d47231a04a7173c47e2f90e5a` with an empty index. Five tracked paths already contained changes, including `Program.cs` and the backend project file. The Phase 1 and two K02 reports were untracked. Temporary builds used HEAD plus the five tracked working-tree versions. The only authorized repository edit is this report. Prior Phase 1 evidence remains above.

### Human account and audit evidence

The authorized Admin request created a synthetic STAFF user (201) and persisted that role. The new user logged in (200). A STAFF user-create request returned 403 and left no target row. The authorized deactivation returned 200, persisted `IsActive=false`, and subsequent fresh login returned 401. For that target, the `audit_logs` query returned zero rows after creation and deactivation. This confirms a missing target audit record in the sampled user administration paths. It does not establish the behavior of every other audit sink.

K04-F01 and F02 remain source findings. `Program.cs` `OnTokenValidated` revalidates device authority while the human branch has no current-state lookup. `UsersController.Create` in `Controllers/AuthControllers.cs` resolves requested role codes under the class Admin policy. `UpdateStatus` looks up the supplied target ID. No existing-account role-grant endpoint was identified there. Stale human JWT use, live human hub revocation and privileged target/grant behavior remain unverified at runtime. Project Head and the authentication owner must confirm the grant ceiling, protected targets, branch boundary and revocation window before any remediation.

### Device proof, replay and credential findings

Two synthetic devices with separate credentials exercised the existing HTTP challenge and proof handlers with a controllable service clock. Valid proof returned 200. Consumed, expired, and cross-device challenges returned 401. Two concurrent uses of one challenge produced one 200 and one 401. A credential from another device was refused (401). A Device JWT presented to the sampled human endpoint and a human JWT presented to the sampled device endpoint both returned 403. Authorized revocation returned 200, its audit record matched actor, target and UTC timestamp, and the revoked credential could no longer obtain a challenge (401). The persisted device-security sample contained two successful proof events, three invalid-challenge events and a denied cross-device credential event. Credential rotation beyond the Phase 1 controlled re-enrollment evidence remains unverified.

| Finding | Evidence and impact | Minimum proposed correction and approval |
|---|---|---|
| K04-F06 — Enrollment revision does not invalidate an otherwise current device JWT | In the isolated fixture, a committed revision increase preserved the active credential. The previously issued device token still received HTTP 200 on `GET /api/auth/me`. `Authentication/JwtTokenService.cs` `GenerateDeviceToken` does not emit a revision claim, and `Authentication/DeviceEnrollment.cs` `IsCurrentAsync` checks the active credential by device and thumbprint. This verifies a revision-only invalidation gap on the sampled endpoint. Credential revocation worked separately. | K01/R01 and Project Head must decide whether revision updates invalidate tokens independently of credentials. If required, bind issued tokens and authorization to the current revision in those two files and review the `Program.cs` and `AgentHub.cs` checks for HTTP and SignalR. Agree legacy behavior before a rollout. No source change is approved here. |
| K04-F07 — User creation and deactivation omit target audit records | The unauthorized write left no row. The authorized create and deactivate operations persisted business state, with zero `audit_logs` rows for the target. Neither `UsersController.Create` nor `UpdateStatus` writes an audit record in the reviewed implementation. | Authentication/audit owner and database owner should approve a consistent actor/target/result event and transaction behavior. Candidate source is `Controllers/AuthControllers.cs` and the existing audit repository. Retest each authorized action and denied write. |

### PostgreSQL TLS and documentation

The disposable PostgreSQL 17.11 cluster listened on `127.0.0.1:59874` with SCRAM and a temporary CA/leaf containing a matching IP SAN. `psql` with explicit CA and `verify-full` verified the actual target over TLS 1.3. A mismatched hostname was rejected. No trust-store import was used. Npgsql using the same CA and `VerifyFull` failed Windows Schannel credential acquisition with `0x8009030E`. It did not apply migrations to the TLS target. Production application startup, actual Scalar/OpenAPI restriction under a running Production host, SPA fallback, and real HTTPS/WSS remain blocked.

Targeted Development tests ran against a separate explicitly verified database in the disposable local cluster. The development-only connection used the existing Development database policy and a scoped runtime role. Existing migrations were applied to that database with the isolated-only guard. Production TLS settings were preserved.

A fresh Development TestServer check returned HTTP 200 for both OpenAPI and Scalar. OpenAPI declared Bearer security for the Users and device-acknowledgement operations and omitted it on anonymous login. Neither returned document contained the current synthetic signing key or test database password. The probe used in-process HTTPS request semantics. It provides no Production or network TLS evidence.

### Sensitive logging and frontend handoff

The targeted lifecycle/proof run scanned **14 synthetic canaries** spanning password, JWT, certificate thumbprint, challenge and signature categories. It compared exact, URI-encoded and JSON-escaped representations in **three destinations**. Console and rolling file captured diagnostics, and the audit check scanned selected persisted security and revocation records. Each destination returned **zero canary matches**. This covers authorized and rejected authentication, device replay denial, and denied user writes. Raw structured properties, arbitrary exception paths containing sensitive input, bootstrap failure logs, connection-string credentials, response logging, real WSS and browser output remain unverified.

`frontend/GamingCafeAdmin/src/services/api.ts:18–26` attaches a bearer header to Axios request configuration. `src/pages/UsersPage.tsx:28,62` and `src/pages/SettingsPage.tsx:33` log whole error objects. Those objects may serialize request headers, configuration or response fields. The frontend owner should test a synthetic rejected request in the browser and inspect every configured console/reporting sink. If a leak is found, replace whole-object logging at these sites with an approved status, category and correlation ID. Browser exposure remains a candidate, and frontend changes require separate approval.

### Fresh build and regression results

| Check | Phase 2 result |
|---|---|
| Backend API Debug and Release | Both passed with zero warnings and errors. |
| Backend unit | 124 passed, 2 failed. Same two K03 acknowledgement expectation failures listed in Phase 1. |
| Security | 13 passed, 3 failed. Same three Windows PKCS#12 fixture failures. |
| Targeted PostgreSQL | Three executed and passed as harness executions, including both existing K01 lifecycle cases. The Phase 2 harness records the enrollment and audit findings above as observed outcomes. The station workflow separately ran one case and reproduced HTTP 500 at line 307. The Development documentation probe ran one case and passed. |
| Full solution | Same four Agent CS0103 errors and 87 compile-blocked Agent-dependent cases. The exact four-file exclusions are the same as in Phase 1 and were applied only to the temporary integration build. |

K03 retains the acknowledgement contract review, R01 retains the Agent build, M01/M03 and database review retain the station fixture, and the Windows runner/security owners retain the PKCS#12 issue. A confirmed audit or enrollment-policy correction requires the responsible owner and explicit implementation approval. Project Head review remains pending.

### Acceptance and suggested Jira comment

**Permission and identity evidence — Partial.** Authorized lifecycle, device proof, replay denial and credential revocation are recorded. Human token lifetime after account changes, administrative target/grant policy, enrollment revision policy and branch authorization remain open.

**Sensitive logging evidence — Partial.** Three sampled destinations had zero canary matches. Complete exception, structured logging, bootstrap and browser evidence is pending.

> K04 Phase 2 verified synthetic device proof and rejection controls and reproduced a revision-only device-token invalidation gap plus missing target audit records for user creation/deactivation. The sampled console, file and persisted audit sinks had zero canary matches. Verified PostgreSQL TLS worked with psql, while the Windows Npgsql handshake blocked the Production application check. Please confirm the revocation, grant and audit requirements before approving security changes.

### Phase 2 scenario reconciliation

| ID | Phase 1 | Phase 2 | New evidence or remaining blocker | Owner |
|---|---|---|---|---|
| K04-001 | PASS | PASS | Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC |
| K04-002 | PASS | PASS | Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC |
| K04-003 | PASS | PASS | Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC |
| K04-004 | PASS | PASS | Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC |
| K04-005 | PASS | PASS | Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC |
| K04-006 | PASS | PASS | Phase 1 evidence retained. SUPER_ADMIN/ADMIN read and STAFF denial on Users. Existing HTTP lifecycle suite extends coverage for supported human roles. | Authentication/RBAC |
| K04-007 | PASS | PASS | Phase 1 evidence retained. SUPER_ADMIN/ADMIN read and STAFF denial on Users. Existing HTTP lifecycle suite extends coverage for supported human roles. | Authentication/RBAC |
| K04-008 | PASS | PASS | Phase 1 evidence retained. SUPER_ADMIN/ADMIN read and STAFF denial on Users. Existing HTTP lifecycle suite extends coverage for supported human roles. | Authentication/RBAC |
| K04-009 | BLOCKED | BLOCKED | Phase 1 evidence retained. Approved Admin grant ceiling and protected-target hierarchy pending Project Head/RBAC review. K04-F02 is a source finding. | Authentication/RBAC |
| K04-010 | NOT RUN | NOT RUN | Phase 1 evidence retained. Self-role change and downgraded existing-token behavior. K04-F01 identifies the missing human-state recheck in the reviewed path. | Authentication/RBAC |
| K04-011 | NOT RUN | NOT RUN | Phase 1 evidence retained. Self-role change and downgraded existing-token behavior. K04-F01 identifies the missing human-state recheck in the reviewed path. | Authentication/RBAC |
| K04-012 | PASS | PASS | Authorized deactivation returned 200, persisted the inactive flag and fresh login returned 401. | Authentication/RBAC |
| K04-013 | NOT RUN | NOT RUN | Phase 1 evidence retained. Existing-token revocation following deactivation and reactivation. | Authentication/RBAC |
| K04-014 | NOT APPLICABLE | BLOCKED | Refresh after deactivation is unavailable in the reviewed API. Confirm requirement and design with the authentication owner. | Authentication/RBAC |
| K04-015 | NOT APPLICABLE | BLOCKED | No logout or refresh revocation endpoint was identified. Owner must decide expected revocation semantics. | Authentication/RBAC |
| K04-016 | NOT APPLICABLE | BLOCKED | No refresh rotation or replay endpoint was identified. Owner must confirm intended lifecycle. | Authentication/RBAC |
| K04-017 | PASS | PASS | Phase 1 evidence retained. Direct PostgreSQL provisioner created and hashed one administrator. | Authentication/RBAC |
| K04-018 | PASS | PASS | Phase 1 evidence retained. Two simultaneous provisioner calls on separate contexts produced one winner and one persisted user. Repeat provisioning also rejected. | Authentication/RBAC |
| K04-019 | PASS | PASS | Phase 1 evidence retained. Synthetic bootstrap password differed from persisted hash and had zero console/file matches in the direct-service fixture. Interactive CLI remains separate. | Authentication/RBAC |
| K04-020 | PASS | PASS | Phase 1 evidence retained. `Security_UnapprovedDeviceLogin_IsStrictlyDenied` exercises pending device rejection. | K01/R01 |
| K04-021 | BLOCKED | PASS | Approved synthetic device proof returned 200 over the existing HTTP contract. | K01/R01 |
| K04-022 | NOT RUN | NOT RUN | Revocation challenge rejection verified. Rejected-registration authentication is distinct and was not rerun. | K01/R01 |
| K04-023 | PASS | PASS | Authorized credential revoke returned 200 and a later challenge returned 401. | K01/R01 |
| K04-024 | PASS | PASS | Wrong-device credential and challenge each returned 401. Enrollment revision-only JWT invalidation is a separate confirmed policy gap. | K01/R01 |
| K04-025 | PASS | PASS | Phase 1 evidence retained. `RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` rejected mismatched device identity and stale heartbeat sequence in the SignalR test host. | K01/R01 |
| K04-026 | PASS | PASS | Phase 1 evidence retained. `AgentHub_AcknowledgeCommand_RejectsCrossDeviceAndRevokedDevice`, `Security_DeviceToken_DoesNotHaveAdminClaims`, and scoped identity checks. This is sampled human/device separation. | K01/R01 |
| K04-027 | PASS | PASS | Device-to-human and human-to-device probes each returned 403. | K01/R01 |
| K04-028 | BLOCKED | PASS | A consumed challenge returned 401. | K01/R01 |
| K04-029 | NOT RUN | PASS | A controllable challenge clock expired the proof. Response was 401. | K01/R01 |
| K04-030 | NOT RUN | PASS | Concurrent submissions of one challenge produced one 200 and one 401. | K01/R01 |
| K04-031 | PASS | PASS | Phase 1 controlled re-enrollment evidence retained. Fresh credential rotation was not rerun. | K01/R01 |
| K04-032 | PASS | PASS | Phase 1 evidence retained. `RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` verifies simulated Admin/device audience separation for a device-status event and authenticated device reconnect. Arbitrary group admission and real WSS remain separate. | K01/R01 |
| K04-033 | PASS | PASS | Fresh console, file and sampled audit scan found no JWT marker. | Backend logging/security |
| K04-034 | PASS | PASS | Fresh console, file and sampled audit scan found no password marker. | Backend logging/security |
| K04-035 | PASS | PASS | Fresh console, file and sampled audit scan found no credential thumbprint marker. | Backend logging/security |
| K04-036 | PASS | PASS | Phase 1 evidence retained. JWT/header, password, rejected proof credential, generic query and hub query canaries. Two captured sinks, zero matches. Coverage is limited to the exercised requests. | Backend logging/security |
| K04-037 | PASS | PASS | Phase 1 evidence retained. JWT/header, password, rejected proof credential, generic query and hub query canaries. Two captured sinks, zero matches. Coverage is limited to the exercised requests. | Backend logging/security |
| K04-038 | NOT RUN | NOT RUN | Phase 1 evidence retained. Sensitive exception payload, connection credential and persisted audit canary coverage. | Backend logging/security |
| K04-039 | NOT RUN | NOT RUN | Phase 1 evidence retained. Sensitive exception payload, connection credential and persisted audit canary coverage. | Backend logging/security |
| K04-040 | NOT RUN | PASS | Sampled persisted device security and revocation audit records contained zero of 14 synthetic canaries. Other audit producers remain open. | Audit/database |
| K04-041 | PASS | PASS | Phase 1 evidence retained. Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting |
| K04-042 | PASS | PASS | Phase 1 evidence retained. Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting |
| K04-043 | PASS | PASS | Phase 1 evidence retained. Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting |
| K04-044 | PASS | PASS | Phase 1 evidence retained. Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting |
| K04-045 | PASS | PASS | Phase 1 evidence retained. `AuthPolicy` returned 429 after its bounded threshold. No Retry-After observed. | Backend hosting |
| K04-046 | PASS | PASS | Phase 1 evidence retained. A separate TestServer probe allowed the first 30 same-partition requests, rejected the 31st with 429, returned 400 from a different synthetic peer, and returned 400 from the original peer after the configured window. Production proxy behavior remains unverified. | Backend hosting |
| K04-047 | PASS | PASS | Phase 1 evidence retained. A separate TestServer probe allowed the first 30 same-partition requests, rejected the 31st with 429, returned 400 from a different synthetic peer, and returned 400 from the original peer after the configured window. Production proxy behavior remains unverified. | Backend hosting |
| K04-048 | PASS | PASS | Revocation audit verified the authenticated actor and target. | Audit/authentication |
| K04-049 | PASS | PASS | Revocation audit verified the authenticated actor and target. | Audit/authentication |
| K04-050 | PASS | FAIL | User creation and deactivation committed with zero target audit rows. Device revocation still matched actor, target and UTC timestamp. | Audit/authentication |
| K04-051 | NOT RUN | NOT RUN | Phase 1 evidence retained. Authenticated cross-branch resource boundary. Schema and branch foundation tests only establish persistence behavior. | Audit/authentication |
| K04-052 | PASS | PASS | Fresh Development OpenAPI and Scalar returned 200. Sampled bearer metadata and document canary checks passed. | OpenAPI/hosting |
| K04-053 | BLOCKED | BLOCKED | Production startup remains blocked at the Windows Npgsql TLS handshake. | OpenAPI/hosting |
| K04-054 | BLOCKED | BLOCKED | psql VerifyFull negotiated TLS 1.3 and rejected hostname mismatch. .NET Production HTTPS and WSS remain blocked. | Hosting/R01 |
| K04-055 | NOT RUN | NOT RUN | Phase 1 evidence retained. Connection expiry and revocation combined requirement. Existing device revocation evidence is separate from expiry-driven closure and live human role changes. | Hosting/R01 |
| K04-056 | BLOCKED | BLOCKED | Phase 1 evidence retained. Frontend source locations identified. Browser runtime and frontend-owner validation pending. | Frontend |
| K04-057 | PASS | PASS | Phase 1 evidence retained. `CommandAcknowledgement_PreservesExpiredStatus`, existing command deadline tests and completion success duplicate/rollback tests cover bounded backend result replay. Agent execution/reconnect coverage remains blocked. | K03/K02 |
| K04-058 | PASS | PASS | Phase 1 evidence retained. `CommandAcknowledgement_PreservesExpiredStatus`, existing command deadline tests and completion success duplicate/rollback tests cover bounded backend result replay. Agent execution/reconnect coverage remains blocked. | K03/K02 |
| K04-059 | PASS | PASS | STAFF user creation returned 403 and the attempted target row was absent. | Authentication/RBAC |
| K04-060 | FAIL | FAIL | The two backend, three security, one station and four Agent failure identities were reproduced. | Integration owners |

**Unique scenario totals:** 43 PASS, 2 FAIL, 7 BLOCKED, 8 NOT RUN, 0 NOT APPLICABLE. Repeated runs are evidence for existing IDs and do not change the 60-item inventory.

### Closing integrity

SHA-256 comparison covered 589 opening paths, including 195 protected files. This report was the only changed path. The earlier Phase 1 sections remain in the document. The prefix check did not establish byte-for-byte identity for those sections. HEAD and the empty index remained unchanged, and both Git diff checks passed. The disposable PostgreSQL cluster, temporary certificates, test harnesses and raw logs were removed after verifying the cleanup target. No primary database was accessed and Jira was left unchanged.

## Phase 3 — Final local verification and correction readiness

**Status:** Partially completed. Authentication contract decisions and Production environment blockers remain.

### Baseline and scope

Dev-kar opened at c17968bc407fe91d47231a04a7173c47e2f90e5a with the same five tracked modifications and three untracked reports recorded by Phase 2. The index was empty. The opening report SHA-256 was 8612001FF18CB896DBAFE82E8B2A0B632A62049D5C16F94B3697FC51A0338C74. Earlier phases are preserved as the original byte prefix. Builds used a temporary copy of HEAD overlaid with existing tracked modifications. Only this append changes the repository.

### Runtime verification and boundaries

| Scope | Fresh result | Acceptance boundary |
|---|---|---|
| Human lifecycle and denial | Authorized Admin created synthetic STAFF (201) and persisted that role. Login and protected profile returned 200. STAFF create was denied (403) and the attempted row was absent. Authorized deactivation returned 200, persisted inactive state, and fresh login returned 401. | K04-F01 human stale-token read/write, downgrade replay and revocation of existing human hub connections were not executed. Phase 2 measured fresh login and ordinary denial only. Phase 3 preserved that distinction. There is no existing-account role update route in the reviewed controller. No role-change endpoint or fixture downgrade was invented. |
| Administrative hierarchy | The supported Admin-to-STAFF creation path worked and the STAFF denial remained effective. | K04-F02 elevated grants, self-escalation and cross-branch bypass were not exercised. Project Head must confirm the intended role ceiling, protected target rules and branch scope. |
| Device enrollment authority | Phase 2 already recorded revision-only invalidation failure with the credential still active. Phase 3 source review confirmed device ID, thumbprint, role and token type claims. No enrollment revision claim is emitted. DeviceEnrollment.IsCurrentAsync checks current credentials, and Program.cs also checks credential status and expiry. Hub authorization and heartbeat/acknowledgement identity checks remain separate enforcement surfaces. | K04-F06 is confirmed by the preserved Phase 2 runtime evidence and current source. The stale-token case was not re-executed. Do not infer revoked credentials remain usable. |
| User administration audit | K04-F07 reproduced. Authorized creation and deactivation committed, with zero audit rows matching the target ID, actor ID or target username. Searches included the serialized audit row fields, beyond the primary target column. Four security events were present in the sampled fixture. The existing K01 approval/rejection integration test also passed. | This confirms the sampled audit gap for those user writes. The responsible owner must approve event naming, action/result, actor/target identity, UTC timestamp, sanitized details, branch scope and transaction requirements. |
| Structured logging | One query canary exercised ExceptionHandlingMiddleware with a benign operational exception and capture of the original Serilog event. It returned generic HTTP 500 and a correlation property, with zero matches across the response, raw properties, rendered message and exception object. The exception object was retained. | The case did not place a sensitive value inside exception content. K04-038 remains unverified for that class of data. Raw live-host diagnostics, bootstrap failure, connection configuration, EF Core diagnostic sink coverage, WSS and browser paths remain pending. |
| Persisted log evidence | Three synthetic markers representing password and human JWTs yielded zero matches in sampled audit/security records. Exact, URI-encoded and JSON-escaped representations were checked. | Phase 3 total is four unique canaries across password, JWT and query categories. This complements the earlier console/file evidence. Frontend whole-error logging at UsersPage.tsx:28,62 and SettingsPage.tsx:33 remains a source candidate for frontend-owner testing. |

### TLS diagnosis and isolated environment

A new PostgreSQL 17.11 cluster bound to 127.0.0.1:57261 with SCRAM, a temporary CA and IP-SAN leaf. Actual database, address, port, role and server version were checked before use. psql with VerifyFull and explicit CA negotiated both TLS 1.3 and TLS 1.2. The TLS 1.2 run capped the protocol only on the disposable server. Npgsql with VerifyFull failed at Schannel AcquireCredentialsHandle with 0x8009030E under both server settings, before migrations and before peer trust or hostname verification could complete. The failing stage is local client credential acquisition. The specific Windows profile or key-access cause remains undetermined. The PostgreSQL private key stayed in the disposable server workspace. No Windows trust store or system setting was changed.

Existing migrations ran only on the separate verified Development database. A restricted runtime role was used for the application harness. Production requires a host and process identity capable of completing .NET Schannel negotiation, with the temporary CA verified through application-scoped settings. Windows runner/security and hosting owners must provide or approve that environment. Production startup, real HTTPS/WSS, and Production Scalar/OpenAPI fallback remain blocked. Phase 2 Development documentation results are retained.

### Refresh, logout and token policy decision

AuthController exposes human login and the current identity endpoint. JwtTokenService issues access tokens with configurable defaults of 480 minutes for humans and 60 for devices, and Program.cs allows 30 seconds of clock skew. Hub configuration closes on authentication expiry. No backend refresh rotation, refresh revocation or server-side logout endpoint was found. Frontend AuthContext.tsx clears local session state and stops SignalR on logout. Database/Scripts/16_auth_refresh_and_branch_scope.sql contains a token-version and refresh-token schema foundation, embedded by GamingCafe.Api.csproj. The verified database built through the current EF migration chain had neither staff_refresh_tokens nor users.token_version. No active runtime contract was established from that SQL asset.

Project Head and Authentication/RBAC must decide access lifetime, timing of deactivation and role-change enforcement, refresh rotation and reuse handling, server logout/revocation, and existing hub invalidation. The three refresh/logout scenarios remain blocked pending that decision.

### Security correction approval matrix

| Finding and category | Impact and pending policy | Candidate files and minimum change | Schema, Agent and frontend impact | Required regression and approvals |
|---|---|---|---|---|
| F01 — unconfirmed human authorization candidate | Current source does not reload human state on every token validation. Revocation timing and live-hub behavior require policy. | Program.cs, Authentication/JwtTokenService.cs and Hubs/AgentHub.cs. If immediate revocation is required, validate active status/current authorization and define connection reauthorization. | Current-state lookup can use existing data. Any durable token version or revocation storage requires separate database review. Coordinate frontend session handling. Avoid changing Device policy. | Verify current-account policy, expiry, authorized role changes, denied writes and live hub invalidation. Authentication/RBAC and Project Head approvals. |
| F02 — unconfirmed grant hierarchy candidate | Admin user creation accepts existing role codes. Approved grant ceiling, protected targets and branch boundaries remain pending. | Controllers/AuthControllers.cs and approved authorization policy. Apply grant and target checks before persistence once policy is agreed. | No migration assumed for checks against existing identity/scope. Any new branch model needs database review. Admin role controls need matching UI behavior. Agent unaffected. | Verify permitted grants, denied writes and branch boundaries under the agreed policy. Authentication/RBAC, frontend and Project Head approvals. |
| F06 — confirmed Phase 2 device revision gap | Revision-only state changes did not invalidate an otherwise active credential token in the sampled Phase 2 path. Decide whether revision enforces immediate invalidation. | Authentication/JwtTokenService.cs, Authentication/DeviceEnrollment.cs, Repositories/Repositories.cs, Program.cs and Hubs/AgentHub.cs. Bind approved tokens to current persisted revision and reject outdated claims with clear fail-closed reconnect behavior. Serialize or recheck against concurrent enrollment, rotation and revocation. | Reuse the existing device revision if approved. Agree legacy missing-claim rollout, reconnect and existing connections with Agent owners. No frontend contract change identified. Any extra persistence is separately approved. | Test missing/old/current bindings, rotation, revocation, enrollment races, heartbeat/ack identity and both existing and reconnecting hubs. K01, R01, Authentication and Project Head approvals. |
| F07 — confirmed user administration audit gap | Creation and deactivation commit without matching audit events. Missing audit attribution impairs investigation. | Controllers/AuthControllers.cs and existing audit repository/DbContext integration. Derive actor from authenticated principal, target from persisted user, approved branch scope, result and UTC timestamp. Use existing transaction and sanitize details. | Reuse AuditLog storage. Schema change only if agreed audit fields cannot be represented. Agent unaffected. Frontend may consume the existing audit views. | Verify successful creation/deactivation, denied operation, rollback, duplicate/retry semantics and actor provenance. Authentication, audit/database and Project Head approvals. |
| F04/F05 — logging candidates | Whole frontend errors and raw backend exceptions can contain contextual data. No leak was observed in Phase 3 sampled paths. | frontend/GamingCafeAdmin/src/pages/UsersPage.tsx, SettingsPage.tsx and backend/GamingCafeApi/Middleware/ExceptionHandlingMiddleware.cs. Standardize safe categories and correlation metadata after the owners agree diagnostic needs. | No schema or Agent change expected. Frontend reporting and approved restricted diagnostics need separate review. | Browser and backend sink canary checks, exception safety and useful correlation. Frontend, backend logging/security and Project Head approvals. |
| Environment and session policy | Schannel remains blocked, and refresh/logout behavior is undecided. | Hosting/Windows runner configuration in an authorized environment. AuthControllers.cs, JwtTokenService.cs and AuthContext.tsx only after a session policy decision. | No OS changes or new endpoints/tables approved by this phase. Assess app, client and database impacts once requirements exist. | Repeat VerifyFull startup and Production documentation checks. Obtain Project Head, Authentication, Hosting and database approval as applicable. |

### Fresh regression results

- Backend Debug and Release passed with zero warnings and errors.
- Backend suite: 124 passed, 2 failed. The failures were JwtAndAuthTests.AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules and SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers.
- Security suite: 13 passed, 3 failed. The same Windows PKCS#12 fixtures failed in TlsCertificateValidationTests.ActualHttpsConnections_EnforceTrustedCa_IpSan_Hostname_Expiry_Eku_And_Rotation, EphemeralLanCertificates_RejectExpiredAndMismatchedHostnames_AndRequireServerAuthEku and PrivateKeyStorage_EnforcesRestrictedAcl_And_PreservesRsaKeyAccess.
- Focused PostgreSQL: 3 of 4 passed, including both temporary probes and the existing K01 approval/rejection audit test. The first station run hit fixture-owner password authentication while sharing the restricted test process. A separately verified owner-context rerun reproduced the historical HTTP 500 in StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign at line 307.
- Full solution: the same four AgentWorkerService.cs CS0103 errors at 433:17, 437:88, 439:13 and 440:47. The same 87 Agent-dependent integration cases remain blocked. The copied build excluded only the four affected integration files listed in Phase 1. Existing repository tests were preserved.

### Acceptance and ownership

Permission/identity and sensitive logging remain partial. Project Head approval is pending for human revocation, grant hierarchy, branch scope, enrollment revision policy and refresh/logout behavior. The audit gap has fresh runtime evidence and requires authentication/audit owner review. The Phase 2 findings remain valid within their original evidence limits. Jira remains open and no source correction is authorized or implemented.

### Phase 3 scenario reconciliation

| Scenario | Phase 2 | Phase 3 | Fresh runtime evidence or retained blocker | Owner | Required approval |
|---|---|---|---|---|---|
| K04-001 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-002 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-003 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-004 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-005 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-006 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. SUPER_ADMIN/ADMIN read and STAFF denial on Users. Existing HTTP lifecycle suite extends coverage for supported human roles. | Authentication/RBAC | Owner review for scope expansion |
| K04-007 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. SUPER_ADMIN/ADMIN read and STAFF denial on Users. Existing HTTP lifecycle suite extends coverage for supported human roles. | Authentication/RBAC | Owner review for scope expansion |
| K04-008 | PASS | PASS | Fresh STAFF denial returned 403 and the target row was absent. | Authentication/RBAC | Owner review for scope expansion |
| K04-009 | BLOCKED | BLOCKED | Grant and protected-target rules remain pending Project Head and Authentication/RBAC approval. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-010 | NOT RUN | NOT RUN | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Self-role change and downgraded existing-token behavior. K04-F01 identifies the missing human-state recheck in the reviewed path. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-011 | NOT RUN | NOT RUN | No supported existing-account downgrade route was identified. Stale-token replay was not run. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-012 | PASS | PASS | Authorized deactivation persisted inactive state. Fresh login returned 401. | Authentication/RBAC | Owner review for scope expansion |
| K04-013 | NOT RUN | NOT RUN | Authorized deactivation was verified. Existing token and hub revocation remain unverified. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-014 | BLOCKED | BLOCKED | No active refresh endpoint or migrated refresh-token table. Policy pending. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-015 | BLOCKED | BLOCKED | Frontend clears local state only. Server revocation contract pending. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-016 | BLOCKED | BLOCKED | Schema foundation exists as an SQL asset. No active rotation contract was found. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-017 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Direct PostgreSQL provisioner created and hashed one administrator. | Authentication/RBAC | Owner review for scope expansion |
| K04-018 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Two simultaneous provisioner calls on separate contexts produced one winner and one persisted user. Repeat provisioning also rejected. | Authentication/RBAC | Owner review for scope expansion |
| K04-019 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Synthetic bootstrap password differed from persisted hash and had zero console/file matches in the direct-service fixture. Interactive CLI remains separate. | Authentication/RBAC | Owner review for scope expansion |
| K04-020 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. `Security_UnapprovedDeviceLogin_IsStrictlyDenied` exercises pending device rejection. | K01/R01 | Owner review for scope expansion |
| K04-021 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Approved synthetic device proof returned 200 over the existing HTTP contract. | K01/R01 | Owner review for scope expansion |
| K04-022 | NOT RUN | NOT RUN | Phase 2 scoped evidence or blocker retained. Revocation challenge rejection verified. Rejected-registration authentication is distinct and was not rerun. | K01/R01 | Responsible owner approval before correction or integration change |
| K04-023 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Authorized credential revoke returned 200 and a later challenge returned 401. | K01/R01 | Owner review for scope expansion |
| K04-024 | PASS | PASS | Phase 2 scope retained. Revision binding remains a distinct confirmed gap. | K01/R01 | Owner review for scope expansion |
| K04-025 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. `RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` rejected mismatched device identity and stale heartbeat sequence in the SignalR test host. | K01/R01 | Owner review for scope expansion |
| K04-026 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. `AgentHub_AcknowledgeCommand_RejectsCrossDeviceAndRevokedDevice`, `Security_DeviceToken_DoesNotHaveAdminClaims`, and scoped identity checks. This is sampled human/device separation. | K01/R01 | Owner review for scope expansion |
| K04-027 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Device-to-human and human-to-device probes each returned 403. | K01/R01 | Owner review for scope expansion |
| K04-028 | PASS | PASS | Phase 2 scoped evidence or blocker retained. A consumed challenge returned 401. | K01/R01 | Owner review for scope expansion |
| K04-029 | PASS | PASS | Phase 2 scoped evidence or blocker retained. A controllable challenge clock expired the proof. Response was 401. | K01/R01 | Owner review for scope expansion |
| K04-030 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Concurrent submissions of one challenge produced one 200 and one 401. | K01/R01 | Owner review for scope expansion |
| K04-031 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 controlled re-enrollment evidence retained. Fresh credential rotation was not rerun. | K01/R01 | Owner review for scope expansion |
| K04-032 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. `RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` verifies simulated Admin/device audience separation for a device-status event and authenticated device reconnect. Arbitrary group admission and real WSS remain separate. | K01/R01 | Owner review for scope expansion |
| K04-033 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Fresh console, file and sampled audit scan found no JWT marker. | Backend logging/security | Owner review for scope expansion |
| K04-034 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Fresh console, file and sampled audit scan found no password marker. | Backend logging/security | Owner review for scope expansion |
| K04-035 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Fresh console, file and sampled audit scan found no credential thumbprint marker. | Backend logging/security | Owner review for scope expansion |
| K04-036 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. JWT/header, password, rejected proof credential, generic query and hub query canaries. Two captured sinks, zero matches. Coverage is limited to the exercised requests. | Backend logging/security | Owner review for scope expansion |
| K04-037 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. JWT/header, password, rejected proof credential, generic query and hub query canaries. Two captured sinks, zero matches. Coverage is limited to the exercised requests. | Backend logging/security | Owner review for scope expansion |
| K04-038 | NOT RUN | NOT RUN | Benign exception probe found zero query canary matches in raw properties or response. Sensitive exception content remains unverified. | Backend logging/security | Responsible owner approval before correction or integration change |
| K04-039 | NOT RUN | NOT RUN | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Sensitive exception payload, connection credential and persisted audit canary coverage. | Backend logging/security | Responsible owner approval before correction or integration change |
| K04-040 | PASS | PASS | Three password/JWT markers had zero matches in sampled persisted audit/security records. | Audit/database | Owner review for scope expansion |
| K04-041 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting | Owner review for scope expansion |
| K04-042 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting | Owner review for scope expansion |
| K04-043 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting | Owner review for scope expansion |
| K04-044 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting | Owner review for scope expansion |
| K04-045 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. `AuthPolicy` returned 429 after its bounded threshold. No Retry-After observed. | Backend hosting | Owner review for scope expansion |
| K04-046 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. A separate TestServer probe allowed the first 30 same-partition requests, rejected the 31st with 429, returned 400 from a different synthetic peer, and returned 400 from the original peer after the configured window. Production proxy behavior remains unverified. | Backend hosting | Owner review for scope expansion |
| K04-047 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. A separate TestServer probe allowed the first 30 same-partition requests, rejected the 31st with 429, returned 400 from a different synthetic peer, and returned 400 from the original peer after the configured window. Production proxy behavior remains unverified. | Backend hosting | Owner review for scope expansion |
| K04-048 | PASS | PASS | Existing K01 approval/rejection audit test passed. Human audit actor record remained absent. | Audit/authentication | Owner review for scope expansion |
| K04-049 | PASS | PASS | Existing K01 target assertion passed. Human user audit target remained absent. | Audit/authentication | Owner review for scope expansion |
| K04-050 | FAIL | FAIL | User creation and deactivation audit gap reproduced. | Audit/authentication | Responsible owner approval before correction or integration change |
| K04-051 | NOT RUN | NOT RUN | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Authenticated cross-branch resource boundary. Schema and branch foundation tests only establish persistence behavior. | Audit/authentication | Authentication/RBAC and Project Head policy approval |
| K04-052 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Fresh Development OpenAPI and Scalar returned 200. Sampled bearer metadata and document canary checks passed. | OpenAPI/hosting | Owner review for scope expansion |
| K04-053 | BLOCKED | BLOCKED | VerifyFull Npgsql failed at Schannel credential acquisition under both protocol configurations. | OpenAPI/hosting | Hosting/security owner for verified TLS environment |
| K04-054 | BLOCKED | BLOCKED | psql verified TLS 1.3 and 1.2. Production .NET TLS/WSS remain blocked. | Hosting/R01 | Hosting/security owner for verified TLS environment |
| K04-055 | NOT RUN | NOT RUN | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Connection expiry and revocation combined requirement. Existing device revocation evidence is separate from expiry-driven closure and live human role changes. | Hosting/R01 | Responsible owner approval before correction or integration change |
| K04-056 | BLOCKED | BLOCKED | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. Frontend source locations identified. Browser runtime and frontend-owner validation pending. | Frontend | Responsible owner approval before correction or integration change |
| K04-057 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. `CommandAcknowledgement_PreservesExpiredStatus`, existing command deadline tests and completion success duplicate/rollback tests cover bounded backend result replay. Agent execution/reconnect coverage remains blocked. | K03/K02 | Owner review for scope expansion |
| K04-058 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 evidence retained. `CommandAcknowledgement_PreservesExpiredStatus`, existing command deadline tests and completion success duplicate/rollback tests cover bounded backend result replay. Agent execution/reconnect coverage remains blocked. | K03/K02 | Owner review for scope expansion |
| K04-059 | PASS | PASS | Fresh STAFF create denial returned 403 and no target row persisted. | Authentication/RBAC | Owner review for scope expansion |
| K04-060 | FAIL | FAIL | Known backend, TLS fixture, station and Agent failures reproduced. | Integration owners | Responsible owner approval before correction or integration change |

**Totals:** 43 PASS, 2 FAIL, 7 BLOCKED, 8 NOT RUN and 0 NOT APPLICABLE. Each K04 ID occurs once in this Phase 3 table.


### Phase 3 follow-up — 8 December 2026

The repository opened on Dev-kar at c17968bc407fe91d47231a04a7173c47e2f90e5a with an empty staged diff. The report already included a Phase 3 entry. Its opening SHA-256 was 06E69C48BA31D09BED7E4A29394264DD520CAA4AD651E52764236D0B0EF89F2E. The opening manifest covered 589 Git-visible working files, including untracked reports. Builds and the middleware probe ran against a disposable copy with the current working content. Package restore disabled NuGet auditing for the verification invocations. No PostgreSQL server was contacted in this follow-up.

#### Fresh runtime and regression evidence

- Backend Debug and Release built successfully.
- Backend tests returned 124 passed and 2 failed. The same failures were `JwtAndAuthTests.AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules` and `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers` (K03).
- Security tests returned 13 passed and 3 failed. The failures were `TlsCertificateValidationTests.ActualHttpsConnections_EnforceTrustedCa_IpSan_Hostname_Expiry_Eku_And_Rotation`, `TlsCertificateValidationTests.EphemeralLanCertificates_RejectExpiredAndMismatchedHostnames_AndRequireServerAuthEku` and `TlsCertificateValidationTests.PrivateKeyStorage_EnforcesRestrictedAcl_And_PreservesRsaKeyAccess`. Each reproduced the Windows cryptographic file-not-found error in the existing PKCS#12 fixture. The PostgreSQL Schannel result comes from the preserved earlier run.
- The solution build reproduced four CS0103 errors in AgentWorkerService.cs at 433:17, 437:88, 439:13 and 440:47. The 87 Agent-dependent cases and the station test HTTP 500 retain their prior evidence. Focused PostgreSQL fixtures were not rerun in this follow-up.
- A temporary probe invoked the existing exception middleware directly with a synthetic query value and a separate synthetic exception message. It returned a generic HTTP 500 and emitted one original Serilog event with a correlation ID. The probe scanned exact, URI-encoded, form-encoded and JSON-escaped representations with duplicate forms counted once.

| Synthetic canary | HTTP response | Raw structured properties | Rendered message | Captured exception |
|---|---:|---:|---:|---:|
| Query | 0 | 0 | 0 | 0 |
| Exception message | 0 | 0 | 0 | 1 |

This confirms sensitive exception text reaches the raw log event under the exercised middleware path. Live console/file formatting, authentication failure diagnostics, bootstrap failures, EF Core diagnostics and additional audit metadata coverage remain open. Prior sink counts retain their original scope. Browser inspection remains with the frontend owner for the whole-error logging at UsersPage.tsx:28 and :62 and SettingsPage.tsx:33. Real WSS and Production documentation checks retain the hosting blocker.

#### Correction approval addendum

| Finding | Confirmed behavior and impact | Policy, files and proposed minimum correction | Compatibility and regression | Owner and approval |
|---|---|---|---|---|
| K04-F05, confirmed sensitive exception handling gap | One synthetic sensitive value was present in the captured exception. A sink that serializes the exception can retain that value. | Agree diagnostic retention, then update `backend/GamingCafeApi/Middleware/ExceptionHandlingMiddleware.cs` to emit approved error categories and correlation IDs and omit unclassified exception contents from ordinary events. Review `backend/GamingCafeApi/Program.cs` sink policy if restricted diagnostics are required. | No schema, Agent or frontend contract change anticipated. Check raw events, live console/file output, response, correlation and safe diagnostic fields with synthetic values. | Backend logging/security owner and Project Head approval pending. |

The approval matrix above retains F01, F02, F06 and F07. F01 remains a source candidate with stale human-token behavior unverified. The earlier report records fresh-login checks and the absence of a supported role-downgrade API. It records no harness failure as the reason for skipping stale-token verification. F02 remains pending a grant ceiling, protected-target policy and branch scope decision. F06 retains the earlier device revision runtime evidence, and F07 retains the earlier committed user-write and audit-absence evidence. Neither was re-executed here. Audit ownership must confirm whether denied actions produce a separate sanitized denial event, what happens on rollback, and how duplicate/retry writes are identified. Add only the agreed audit events to the existing persistence flow.

**Project Head and Authentication/RBAC decision requested.** Confirm the ADMIN grant ceiling, self-administration rules, branch scope, human token lifetime, timing of deactivation and role-change enforcement, refresh and rotation requirements, logout and revocation requirements, and live SignalR invalidation. K01, R01, Authentication and Project Head approval is required for an enrollment revision contract change, including missing-claim compatibility, reconnect behavior and concurrent revision changes. Hosting and Windows security owners retain the VerifyFull prerequisite. The recorded failure occurs during local Schannel credential acquisition. A capable process identity and application-scoped trust configuration are required to repeat Production startup and documentation restrictions. Approval remains pending for each correction.

#### Reconciled scenario inventory

The previous column uses Phase 2 status. Historical evidence below comes from the preserved verification sections except where the follow-up result is identified explicitly.

| Scenario | Previous | Current | Runtime evidence or remaining blocker | Owner | Required approval |
|---|---|---|---|---|---|
| K04-001 | PASS | PASS | Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-002 | PASS | PASS | Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-003 | PASS | PASS | Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-004 | PASS | PASS | Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-005 | PASS | PASS | Users route anonymous, malformed, expired, issuer/audience, wrong signature and unsigned-token refusals. Future not-before also rejected. Other algorithm combinations were not exercised. | Authentication/RBAC | Owner review for scope expansion |
| K04-006 | PASS | PASS | SUPER_ADMIN/ADMIN read and STAFF denial on Users. Existing HTTP lifecycle suite extends coverage for supported human roles. | Authentication/RBAC | Owner review for scope expansion |
| K04-007 | PASS | PASS | SUPER_ADMIN/ADMIN read and STAFF denial on Users. Existing HTTP lifecycle suite extends coverage for supported human roles. | Authentication/RBAC | Owner review for scope expansion |
| K04-008 | PASS | PASS | Prior Phase 3 STAFF denial returned 403 and the target row was absent. | Authentication/RBAC | Owner review for scope expansion |
| K04-009 | BLOCKED | BLOCKED | Grant and protected-target rules remain pending Project Head and Authentication/RBAC approval. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-010 | NOT RUN | NOT RUN | Self-role change and downgraded existing-token behavior. K04-F01 identifies the missing human-state recheck in the reviewed path. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-011 | NOT RUN | NOT RUN | No supported existing-account downgrade route was identified. Stale-token replay was not run. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-012 | PASS | PASS | Authorized deactivation persisted inactive state. Prior Phase 3 login returned 401. | Authentication/RBAC | Owner review for scope expansion |
| K04-013 | NOT RUN | NOT RUN | Authorized deactivation was verified. Existing token and hub revocation remain unverified. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-014 | BLOCKED | BLOCKED | No active refresh endpoint or migrated refresh-token table. Policy pending. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-015 | BLOCKED | BLOCKED | Frontend clears local state only. Server revocation contract pending. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-016 | BLOCKED | BLOCKED | Schema foundation exists as an SQL asset. No active rotation contract was found. | Authentication/RBAC | Authentication/RBAC and Project Head policy approval |
| K04-017 | PASS | PASS | Direct PostgreSQL provisioner created and hashed one administrator. | Authentication/RBAC | Owner review for scope expansion |
| K04-018 | PASS | PASS | Two simultaneous provisioner calls on separate contexts produced one winner and one persisted user. Repeat provisioning also rejected. | Authentication/RBAC | Owner review for scope expansion |
| K04-019 | PASS | PASS | Synthetic bootstrap password differed from persisted hash and had zero console/file matches in the direct-service fixture. Interactive CLI remains separate. | Authentication/RBAC | Owner review for scope expansion |
| K04-020 | PASS | PASS | `Security_UnapprovedDeviceLogin_IsStrictlyDenied` exercises pending device rejection. | K01/R01 | Owner review for scope expansion |
| K04-021 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Approved synthetic device proof returned 200 over the existing HTTP contract. | K01/R01 | Owner review for scope expansion |
| K04-022 | NOT RUN | NOT RUN | Phase 2 scoped evidence or blocker retained. Revocation challenge rejection verified. Rejected-registration authentication is distinct and was not rerun. | K01/R01 | Responsible owner approval before correction or integration change |
| K04-023 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Authorized credential revoke returned 200 and a later challenge returned 401. | K01/R01 | Owner review for scope expansion |
| K04-024 | PASS | PASS | Phase 2 scope retained. Revision binding remains a distinct confirmed gap. | K01/R01 | Owner review for scope expansion |
| K04-025 | PASS | PASS | `RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` rejected mismatched device identity and stale heartbeat sequence in the SignalR test host. | K01/R01 | Owner review for scope expansion |
| K04-026 | PASS | PASS | `AgentHub_AcknowledgeCommand_RejectsCrossDeviceAndRevokedDevice`, `Security_DeviceToken_DoesNotHaveAdminClaims`, and scoped identity checks. This is sampled human/device separation. | K01/R01 | Owner review for scope expansion |
| K04-027 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Device-to-human and human-to-device probes each returned 403. | K01/R01 | Owner review for scope expansion |
| K04-028 | PASS | PASS | Phase 2 scoped evidence or blocker retained. A consumed challenge returned 401. | K01/R01 | Owner review for scope expansion |
| K04-029 | PASS | PASS | Phase 2 scoped evidence or blocker retained. A controllable challenge clock expired the proof. Response was 401. | K01/R01 | Owner review for scope expansion |
| K04-030 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Concurrent submissions of one challenge produced one 200 and one 401. | K01/R01 | Owner review for scope expansion |
| K04-031 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Phase 1 controlled re-enrollment evidence retained. Prior Phase 3 credential rotation was not rerun. | K01/R01 | Owner review for scope expansion |
| K04-032 | PASS | PASS | `RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` verifies simulated Admin/device audience separation for a device-status event and authenticated device reconnect. Arbitrary group admission and real WSS remain separate. | K01/R01 | Owner review for scope expansion |
| K04-033 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Prior Phase 3 console, file and sampled audit scan found no JWT marker. | Backend logging/security | Owner review for scope expansion |
| K04-034 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Prior Phase 3 console, file and sampled audit scan found no password marker. | Backend logging/security | Owner review for scope expansion |
| K04-035 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Prior Phase 3 console, file and sampled audit scan found no credential thumbprint marker. | Backend logging/security | Owner review for scope expansion |
| K04-036 | PASS | PASS | JWT/header, password, rejected proof credential, generic query and hub query canaries. Two captured sinks, zero matches. Coverage is limited to the exercised requests. | Backend logging/security | Owner review for scope expansion |
| K04-037 | PASS | PASS | JWT/header, password, rejected proof credential, generic query and hub query canaries. Two captured sinks, zero matches. Coverage is limited to the exercised requests. | Backend logging/security | Owner review for scope expansion |
| K04-038 | NOT RUN | FAIL | Direct middleware probe retained one synthetic sensitive value in the raw Serilog exception object. Generic HTTP 500 body, structured properties and rendered message had zero matches. Production sink coverage pending. | Backend logging/security | Backend logging/security and Project Head approval for correction |
| K04-039 | NOT RUN | NOT RUN | Sensitive exception payload, connection credential and persisted audit canary coverage. | Backend logging/security | Responsible owner approval before correction or integration change |
| K04-040 | PASS | PASS | Three password/JWT markers had zero matches in sampled persisted audit/security records. | Audit/database | Owner review for scope expansion |
| K04-041 | PASS | PASS | Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting | Owner review for scope expansion |
| K04-042 | PASS | PASS | Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting | Owner review for scope expansion |
| K04-043 | PASS | PASS | Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting | Owner review for scope expansion |
| K04-044 | PASS | PASS | Approved exact origin, lookalike/null rejection, preflight and credential headers. Additional origins and WSS negotiation matrix remain pending. | Backend hosting | Owner review for scope expansion |
| K04-045 | PASS | PASS | `AuthPolicy` returned 429 after its bounded threshold. No Retry-After observed. | Backend hosting | Owner review for scope expansion |
| K04-046 | PASS | PASS | A separate TestServer probe allowed the first 30 same-partition requests, rejected the 31st with 429, returned 400 from a different synthetic peer, and returned 400 from the original peer after the configured window. Production proxy behavior remains unverified. | Backend hosting | Owner review for scope expansion |
| K04-047 | PASS | PASS | A separate TestServer probe allowed the first 30 same-partition requests, rejected the 31st with 429, returned 400 from a different synthetic peer, and returned 400 from the original peer after the configured window. Production proxy behavior remains unverified. | Backend hosting | Owner review for scope expansion |
| K04-048 | PASS | PASS | Existing K01 approval/rejection audit test passed. Human audit actor record remained absent. | Audit/authentication | Owner review for scope expansion |
| K04-049 | PASS | PASS | Existing K01 target assertion passed. Human user audit target remained absent. | Audit/authentication | Owner review for scope expansion |
| K04-050 | FAIL | FAIL | User creation and deactivation audit gap reproduced. | Audit/authentication | Responsible owner approval before correction or integration change |
| K04-051 | NOT RUN | NOT RUN | Authenticated cross-branch resource boundary. Schema and branch foundation tests only establish persistence behavior. | Audit/authentication | Authentication/RBAC and Project Head policy approval |
| K04-052 | PASS | PASS | Phase 2 scoped evidence or blocker retained. Prior Phase 3 Development OpenAPI and Scalar returned 200. Sampled bearer metadata and document canary checks passed. | OpenAPI/hosting | Owner review for scope expansion |
| K04-053 | BLOCKED | BLOCKED | VerifyFull Npgsql failed at Schannel credential acquisition under both protocol configurations. | OpenAPI/hosting | Hosting/security owner for verified TLS environment |
| K04-054 | BLOCKED | BLOCKED | psql verified TLS 1.3 and 1.2. Production .NET TLS/WSS remain blocked. | Hosting/R01 | Hosting/security owner for verified TLS environment |
| K04-055 | NOT RUN | NOT RUN | Connection expiry and revocation combined requirement. Existing device revocation evidence is separate from expiry-driven closure and live human role changes. | Hosting/R01 | Responsible owner approval before correction or integration change |
| K04-056 | BLOCKED | BLOCKED | Frontend source locations identified. Browser runtime and frontend-owner validation pending. | Frontend | Responsible owner approval before correction or integration change |
| K04-057 | PASS | PASS | `CommandAcknowledgement_PreservesExpiredStatus`, existing command deadline tests and completion success duplicate/rollback tests cover bounded backend result replay. Agent execution/reconnect coverage remains blocked. | K03/K02 | Owner review for scope expansion |
| K04-058 | PASS | PASS | `CommandAcknowledgement_PreservesExpiredStatus`, existing command deadline tests and completion success duplicate/rollback tests cover bounded backend result replay. Agent execution/reconnect coverage remains blocked. | K03/K02 | Owner review for scope expansion |
| K04-059 | PASS | PASS | Prior Phase 3 STAFF create denial returned 403 and no target row persisted. | Authentication/RBAC | Owner review for scope expansion |
| K04-060 | FAIL | FAIL | Fresh backend, security fixture and Agent results matched the prior failures. Station HTTP 500 retained from the existing Phase 3 run. | Integration owners | Responsible owner approval before correction or integration change |

**Totals:** 43 PASS, 3 FAIL, 7 BLOCKED, 7 NOT RUN and 0 NOT APPLICABLE across 60 unique scenarios. K04-038 moved to FAIL. K04-039 retains its broader remaining coverage.

**Status:** TASK 1103 — K04 PHASE 3 PARTIALLY COMPLETED — REMAINING OWNER OR ENVIRONMENT BLOCKERS.

