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



#### Follow-up integrity and cleanup

The closing working-file comparison over the 589 paths found one changed file, this report. The pre-append report bytes were verified as an exact SHA-256-matching prefix. During verification, repository HEAD advanced to d4ed513e7448d885d82b3049d06a7018c7dacd8c and the index changed to reflect the five existing source/test edits and two previously untracked reports. The verification commands did not stage, commit or restore these concurrent Git changes. The build and test results apply to the opening working-file snapshot.


---

## Phase 3 — Final local security verification addendum (9 December 2026)

**Status:** **TASK 1103 — K04 PHASE 3 PARTIALLY COMPLETED — REMAINING OWNER OR ENVIRONMENT BLOCKERS.**

### 1. Executive summary & repository baseline

This addendum records the independently executed runtime verification on branch `Dev-kar` at `04fc5dda77acef3567668f9a1ad0267a76029349`. Prior Phase 1, Phase 2, and 8 December Phase 3 text (`110,918` bytes, UTF-8 without BOM, SHA-256 `65EF2784CDF03B9895AFBB169AFC0DB7267ADBCFDC1E0C45C63F766972F545D4`) are preserved intact as the exact opening byte prefix of this file, including the opening 5-line unstaged block. Zero production source, test, migration, Agent, WPF, DTO, or frontend files were modified. An external opening SHA-256 manifest recorded `589` files (`353` protected paths).

### 2. Authorized isolated environment

| Cluster / Target | Address & Port | PostgreSQL & Role | Verification Guard |
|---|---|---|---|
| Disposable functional cluster | `127.0.0.1:58756` | PostgreSQL `17.11`, owner `gcms_p3_owner`, restricted app role `gcms_p3_app` (`NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION`) | `DatabaseTargetGuard`, `GAMINGCAFE_ISOLATED_TARGET_ONLY=true`, 14 EF migrations applied to `gcms_p3_template`, cloned to `gcms_p3_runtime`, `gcms_p3_fresh_admin`, `gcms_p3_int`; SQL verified `current_database()` & `current_user` before every run. |
| Disposable TLS cluster | `127.0.0.1:50921` | PostgreSQL `17.11`, owner `gcms_tls_owner`, `ssl=on`, temporary root CA + `127.0.0.1` IP-SAN cert (temp workspace only) | `Npgsql` `SslMode=VerifyFull;RootCertificate` + `GAMINGCAFE_ISOLATED_TARGET_ONLY=true` migrated `gcms_p3_tls_db` (14 migrations) over TLSv1.3. |

No access to `gaming_cafe_db`, shared databases, OS trust stores, firewall rules, or physical devices occurred.

### 3. Human JWT lifecycle & administrative role-grant verification (Priorities A1–A3)

- **Bootstrap (`FirstAdminProvisioner` on `gcms_p3_fresh_admin`):** Unauthorized local-operator flag rejected (`UnauthorizedAccessException`), short password (`<12`) rejected (`ArgumentException`), repeated provision rejected (`InvalidOperationException`), BCrypt hash verified and differed from plaintext.
- **A1 — Existing JWT after user deactivation (`K04-013` FAIL, `K04-055` FAIL):**
  - Synthetic `STAFF` user created (`201`), logged in (`200`), `GET /api/auth/me` (`200`), SignalR connected to `/hubs/agent` (`AdminDashboard` group).
  - `PUT /api/users/{id}/status` (`false`) returned `200` and persisted `users.is_active = false`; fresh login returned `401`.
  - **Confirmed defect (`K04-F01`):** Replaying the previously issued `STAFF` JWT returned **HTTP `200`** on `GET /api/auth/me` and **HTTP `200`** on `POST /api/arena/messages`, persisting a row into `player_messages` (`0 -> 1`). The existing SignalR connection stayed open and received **`2` `"HeartbeatReceived"` broadcasts**, and a fresh SignalR connection using the deactivated JWT also succeeded (`true`). Cause: `Program.cs` `OnTokenValidated` validates device enrollment/credentials only and returns immediately for human tokens without rechecking `users.is_active`, token version, or role state.
- **A2 — Existing JWT after role downgrade (`K04-010` BLOCKED, `K04-011` FAIL):**
  - `PUT /api/users/{id}/roles` returned **`404`** — `AuthControllers.cs` exposes no role-update endpoint.
  - Controlled disposable-DB-only downgrade (`user_roles` `ADMIN -> STAFF`) verified: original `ADMIN` JWT continued returning **`200`** on `GET /api/users`, **`201`** on `POST /api/users` (creating a new user after DB downgrade), and retained SignalR `AdminDashboard` access (existing & fresh reconnect). Fresh login returned `roles: ["STAFF"]` and properly received **`403`** on `GET /api/users` and `POST /api/users`.
- **A3 — Administrative role-grant ceiling & hierarchy (`K04-009` FAIL, `K04-F02` CONFIRMED):**
  - Authenticated synthetic `ADMIN` (`p3_admin_a3`) called `POST /api/users` requesting `Roles: ["SUPER_ADMIN"]`: returned **`201 Created`** and persisted `["SUPER_ADMIN"]` in `user_roles`. Creating peer `ADMIN` returned `201`.
  - Calling `PUT /api/users/{superTargetId}/status` (`false`) returned **`200`** and deactivated an active `SUPER_ADMIN` (`is_active = false` in DB). Self-deactivation also returned **`200`**.
  - Confirmed `users.branch_id` column does not exist (`UsersTableHasBranchIdColumn: false`) in current EF schema.

### 4. Device enrollment revision & lifecycle verification (Priority B)

- Inspected `JwtTokenService.GenerateDeviceToken`: claims are `aud`, `device_code`, `device_id`, `exp`, `iat`, `iss`, `nbf`, `role`, `sub`, `thumbprint`, `token_type` (no `enrollment_revision` claim).
- After committing `enrollment_revision` `1 -> 2` while credential stayed `ACTIVE`: original rev-1 JWT still returned **`200`** on `GET /api/auth/me` and `POST /api/devices/commands/ack`, **`Accepted=true`** on SignalR `SendHeartbeat(seq=2)`, and **`true`** on fresh SignalR reconnect (**`K04-F06` reproduced**).
- Credential rotation (`REVOKED` old thumbprint, `ACTIVE` second thumbprint): old JWT immediately returned **`401`** on `/api/auth/me` and was rejected on SignalR `SendHeartbeat` (`OldHubBlockedAfterRotation: true`).
- Device revocation (`/api/devices/approvals/{id}/revoke` -> `200`): immediately closed active SignalR connection (`HubClosedAfterRevoke: true`), rejected subsequent `/api/auth/me` (`401`), and rejected challenge (`401`).
- Rejected device (`POST /api/devices/approvals/{id}/reject`) returned **`401`** on both `/api/auth/device/challenge` and `/api/auth/device/login` (**`K04-022` -> `PASS`**).
- Cross-device ack returned **`403`**; concurrent challenge replay (`Task.WhenAll`) produced `[200, 401]`.
- **Minimum proposed correction (`K04-F06`):** Emit `enrollment_revision` claim in `JwtTokenService.GenerateDeviceToken`; verify active `device.EnrollmentRevision == claimRevision` inside `DeviceEnrollment.IsCurrentAsync`, `Program.cs` `OnTokenValidated`, `DeviceControllers.cs`, and `AgentHub.cs`; abort stale hubs on enrollment bump; coordinate fail-closed legacy-agent rollout with K01/R01/Auth/Project Head before implementation.

### 5. User administration audit verification (Priority C)

- Across authorized `UsersController.Create` (`201`), `UpdateStatus` (`200`), duplicate `Create` (`409`), denied `STAFF` `Create` (`403`), and denied `STAFF` `UpdateStatus` (`403`): `audit_logs` remained unchanged at `5 -> 5` (`0` rows matching target ID, username, or `"user"` action) and `security_events` recorded `0` user-create/deactivation rows (**`K04-F07` reproduced**, **`K04-050` FAIL**). Spoofed `X-Actor-Id` headers and JSON `actorId` properties left `0` spoofed rows.
- **Minimum proposed correction (`K04-F07`):** Within `UsersController.Create` and `UpdateStatus` (`Controllers/AuthControllers.cs`), derive actor strictly from authenticated `NameIdentifier`/`sub` claims, commit sanitized `AuditLog` entries (`USER_CREATED`, `USER_STATUS_CHANGED`, target user ID, outcome, UTC timestamp) inside the same database transaction (no passwords/tokens/raw payloads), and define denied-write security event policy with Authentication/Audit owners.
- **Proposed regression tests (6):** (1) successful user create emits actor/target `AuditLog`; (2) successful status change emits actor/target `AuditLog`; (3) `STAFF` denied `403` write persists no user and records denial if policy requires; (4) simulated audit write failure rolls back user persistence; (5) spoofed `X-Actor-Id`/body cannot forge `audit_logs.user_id`; (6) raw passwords and JWTs are excluded from `audit_logs.details` and `security_events.details`.

### 6. Sensitive logging canary verification (Priority D)

- Executed **12 unique synthetic canaries** across **12 sensitive categories** (`JwtSecretKey`, `DbAppPassword`, `DbOwnerPassword`, `BootstrapPassword`, `StaffPassword`, `AuthFailPassword`, `StaffJwt`, `HeaderTokenCanary`, `QueryCanary`, `SignalRAccessTokenQuery`, `DeviceProofSignature`, `ExceptionMessageCanary`), scanning exact, URL-encoded, and JSON-escaped representations across **7 sink views**:
  - Live Console text, Rolling Serilog file (`logs/server-*.log`), Persisted `audit_logs` + `security_events`, Bootstrap Serilog raw sink, Middleware HTTP 500 body, and Middleware raw `LogEvent.Properties` + rendered message: **0 matches across all 12 categories**.
  - Middleware raw `LogEvent.Exception`: **1 match (`ExceptionMessageCanary`)**, confirming **`K04-038` FAIL / `K04-F05`**: `ExceptionHandlingMiddleware.cs` passes raw `ex` to `_logger.LogError(ex, ...)`, exposing sensitive exception messages to sinks that serialize `Exception`.
- **Remaining logging gaps (`K04-039` NOT RUN):** Interactive elevated Windows CLI `--provision-first-admin` exception/prompt logging and unexercised non-auth controller exception paths.

### 7. Production TLS diagnosis & OpenAPI / Scalar / Frontend checks (Priorities E, F, G)

- **Production TLS (`K04-053` PASS, `K04-054` PASS):**
  - Diagnosis of prior `0x8009030E` (`SEC_E_NO_CREDENTIALS`): When executed outside the restricted Windows sandbox token under an interactive user profile (`BypassSandbox: true`) using application-scoped `SslMode=VerifyFull;RootCertificate=<ca.crt>` (without modifying machine trust stores or weakening `VerifyFull`), `Npgsql 10.0.0` negotiated PostgreSQL 17.11 **TLSv1.3 (`TLS_AES_256_GCM_SHA384`)**, applied all 14 EF migrations, and rejected both hostname mismatch (`Host=localhost`) and untrusted CAs (`RemoteCertificateValidationCallback`).
  - Launched `GamingCafe.Api.dll` under `ASPNETCORE_ENVIRONMENT=Production` with Kestrel HTTPS: `GET /api/health` (`200`), `GET /api/health/ready` (`200`), `GET /openapi/v1.json` (`404`, no SPA HTML), `GET /scalar/v1` (`404`, no SPA HTML), `GET /dashboard` (`200` SPA fallback HTML), exact CORS allowed vs lookalike rejected, plaintext HTTP on HTTPS port rejected (`HttpRequestException`), `POST /api/auth/login` (`200`), and real SignalR **`wss://`** connected over TLS.
  - **Operational prerequisite:** Hosting identity must retain Windows user Schannel/DPAPI credential access (the sandboxed runner token blocked both Schannel `VerifyFull` and PKCS#12 test imports).
- **Development OpenAPI, Scalar & Rate Limit (`K04-052` PASS, `K04-045` PASS):**
  - Live Development HTTP check confirmed `/openapi/v1.json` (`200`, `102` path keys, Bearer scheme on `/api/users` and `/api/devices/commands/ack`, omitted on `/api/auth/login`, `0` embedded secret leaks), `/scalar/v1` (`200`, title `"Gaming Cafe Management API"`), `/scalar/scalar.js` (`200`), and `AuthPolicy` (`30 x 400`, `3 x 429` with `HasRetryAfter=False`).
- **Browser Automation Limitation & Frontend Sensitive Logging (`K04-056` BLOCKED):**
  - Antigravity `browser` subagent could not attach to Chromium (`DevToolsActivePort ENOENT` — Chrome remote debugging not running).
  - Read-only code inspection + Vite proxy verification (`200` on `/` and `/api/health`) + live Node `axios 1.7.9` request against the isolated backend confirmed **`AXIOS_ERR_CONTAINS_AUTH=true`**: Axios attaches `err.config.headers.Authorization = "Bearer <token>"` to rejected error objects passed to `console.error(err)` at `src/pages/UsersPage.tsx:28,62`, `SettingsPage.tsx:33`, `RolesPage.tsx:22`, `SecurityEventsPage.tsx:26`, `SecurityPoliciesPage.tsx:27`, and `src/contexts/AuthContext.tsx:57`. Notably, `frontend/GamingCafeAdmin/index.html` mounts `/AdminDashboard/src/main.tsx` (which uses `readApiError` and has `0` `console.error` calls), leaving `src/pages/*` as legacy/unmounted pages sharing `apiClient`.

### 8. Refresh/logout policy decision package (Priority H)

- `AuthController` provides `POST /api/auth/login`, `POST /api/auth/device/challenge`, `POST /api/auth/device/login`, and `GET /api/auth/me` only (human token lifetime default `480` min; device `60` min; `30s` skew).
- `Database/Scripts/16_auth_refresh_and_branch_scope.sql` (embedded resource) defines `staff_refresh_tokens`, `users.token_version`, and `users.branch_id`, **none of which exist in the active 14 EF Core migrations**.
- **Project Head & Auth/RBAC decisions requested (`K04-014..016` BLOCKED):** Approved human JWT lifetime, immediate deactivation/role-downgrade enforcement (`users.token_version` or per-request DB check), SignalR human revocation trigger, refresh-token rotation & reuse-detection policy, server-side logout revocation, and rollout path for `16_auth_refresh_and_branch_scope.sql`.

### 9. Fresh builds & regression matrix (Priority I)

| Verification | Current 9 Dec 2026 Result | Notes & Blocker Ownership |
|---|---|---|
| Backend API Debug & Release builds | **Passed** (`0` warnings, `0` errors) | Built cleanly with `--no-restore` (`src-copy` also restored & built cleanly). |
| Full Solution Debug (`GamingCafe.slnx`) | **Failed** (4 `CS0103` errors) | Same R01-owned `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs` lines `433,17`, `437,88`, `439,13`, `440,47`. |
| `Tests/BackendTests/GamingCafe.Api.Tests.csproj` | **124 passed, 2 failed, 0 skipped** (126) | Pre-existing K03 `ACKNOWLEDGED` receipt failures in `JwtAndAuthTests` line 382 and `SessionPricingAndLifecycleTests` line 729. |
| `Tests/SecurityTests/GamingCafe.SecurityTests.csproj` | **16 passed, 0 failed, 0 skipped** (16) | All 3 previously failing Windows PKCS#12 tests (`TlsCertificateValidationTests`) passed when executed outside sandbox. |
| Isolated `Tests/IntegrationTests` (`src-copy`, 4 Agent-dependent files excluded) | **62 passed, 1 failed, 0 skipped** (63) | Run against `gcms_p3_int` + `gcms_branch_stage1_test_p3` (`Persist Security Info=true`). Sole failure: pre-existing `StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign` line 307 (`Expected: OK, Actual: InternalServerError`). 87 Agent-dependent cases remain compile-blocked. |

### 10. Updated 60-scenario summary & correction approval matrix

- **Unique K04 totals (60 scenarios):** **46 PASS**, **7 FAIL** (`K04-009`, `011`, `013`, `038`, `050`, `055`, `060`), **5 BLOCKED** (`K04-010`, `014..016`, `056`), **2 NOT RUN** (`K04-039`, `051`), **0 NOT APPLICABLE**.
- **Scenario status transitions vs prior 8 Dec Phase 3 follow-up:**
  - `K04-009`: `BLOCKED -> FAIL` (`ADMIN` created and deactivated `SUPER_ADMIN` at runtime).
  - `K04-010`: `NOT RUN -> BLOCKED` (no role-change endpoint exists in `AuthControllers.cs`).
  - `K04-011`: `NOT RUN -> FAIL` (downgraded `ADMIN` JWT kept `200`/`201` read/write access & hub access).
  - `K04-013`: `NOT RUN -> FAIL` (deactivated `STAFF` JWT kept `200` read/write + `player_messages` write + SignalR).
  - `K04-022`: `NOT RUN -> PASS` (rejected device returned `401` on challenge and login).
  - `K04-053`: `BLOCKED -> PASS` (Production `/openapi/v1.json` & `/scalar/v1` returned `404`, `/dashboard` `200`).
  - `K04-054`: `BLOCKED -> PASS` (`Npgsql` `VerifyFull` TLSv1.3 + Kestrel Production HTTPS + real SignalR `wss://` succeeded outside sandbox).
  - `K04-055`: `NOT RUN -> FAIL` (live device hub closed on revoke, while live human hub stayed connected after deactivation/downgrade).

| Finding ID | Type & Severity | Observed vs Expected | Affected Files & Owners | Minimum Correction & Approvals |
|---|---|---|---|---|
| **K04-F01** (`011`, `013`, `055`) | **Confirmed Defect — High** | Deactivated/downgraded human JWT retains HTTP read/write & open/new SignalR `AdminDashboard` hub (`200`/`201`, `player_messages` persisted). Expected: immediate or policy-bounded rejection across HTTP + SignalR. | `Program.cs` (`OnTokenValidated`), `JwtTokenService.cs`, `AgentHub.cs`, `AuthControllers.cs`; **Auth/RBAC + R01/K01** | Check `users.is_active` and `token_version`/role state in `OnTokenValidated` + hub invocation/abort on revocation; **Auth/RBAC & Project Head approval**. |
| **K04-F02** (`009`, `010`) | **Confirmed Defect — High** | `ADMIN` creates `SUPER_ADMIN` (`201`) and deactivates `SUPER_ADMIN` (`200`), and can self-deactivate (`200`); `users.branch_id` absent. Expected: grant ceiling & target hierarchy enforced. | `Controllers/AuthControllers.cs` (`UsersController.Create`, `UpdateStatus`); **Auth/RBAC** | Enforce caller role ceiling (`ADMIN` cannot assign/modify `SUPER_ADMIN`) & approved branch/self-lockout rules; **Auth/RBAC & Project Head approval**. |
| **K04-F06** (`B`) | **Confirmed Gap — Medium/High** | `EnrollmentRevision` bump (`1 -> 2`) keeps active rev-1 Device JWT usable (`200` HTTP/ack, active & reconnect SignalR). Credential revocation/rotation work immediately. | `JwtTokenService.cs`, `DeviceEnrollment.cs`, `Program.cs`, `AgentHub.cs`, `DeviceControllers.cs`, `Repositories.cs`; **K01/R01/Auth** | Bind `enrollment_revision` claim + DB check + hub close + legacy agent rollout plan; **K01, R01, Auth & Project Head approval**. |
| **K04-F07** (`050`) | **Confirmed Defect — Medium** | `UsersController.Create` (`201`) and `UpdateStatus` (`200`) emit `0` `audit_logs` or `security_events` for actor/target. | `Controllers/AuthControllers.cs`, `Repositories.cs` (`ILogRepository`); **Auth/Audit/DB** | Transactional `AuditLog` persistence derived from authenticated claims + UTC timestamp, sanitized details; **Auth, Audit/DB & Project Head approval**. |
| **K04-F05** (`038`) | **Confirmed Gap — Medium** | `ExceptionHandlingMiddleware` logs raw `ex` object, capturing sensitive exception message in `LogEvent.Exception`. | `Middleware/ExceptionHandlingMiddleware.cs`, `Program.cs`; **Backend Logging/Security** | Sanitize exception logging/destructuring to safe category + correlation ID; **Backend Security & Project Head approval**. |
| **K04-F04** (`056`) | **Candidate / Axios Proven — Medium** | Chrome DevTools blocked (`ENOENT`), but Node `axios 1.7.9` proved rejected `err.config.headers.Authorization` contains bearer token where legacy `src/pages/*` & `AuthContext.tsx:57` call `console.error(err)`. | `frontend/GamingCafeAdmin/src/pages/{Users,Settings,Roles,SecurityEvents,SecurityPolicies}Page.tsx`, `src/contexts/AuthContext.tsx`; **Frontend** | Replace raw `console.error(err)` with `readApiError(err)` or retire legacy unmounted pages; verify in Chromium DevTools; **Frontend owner & Project Head approval**. |
| **K04-H01** (`014..016`, `051`) | **Policy Blocker — High** | `16_auth_refresh_and_branch_scope.sql` is embedded but un-migrated; no refresh/logout endpoints exist. | `AuthControllers.cs`, `JwtTokenService.cs`, `Database/Scripts/16_*.sql`, `AuthContext.tsx`; **Auth/DB** | Project Head decision on refresh rotation, logout revocation, `token_version`, and `branch_id` schema rollout. |

### 11. Jira acceptance criteria & proposed Phase 4

| Jira Acceptance Criterion | Runtime Evidence | Result | Remaining Blocker & Owner |
|---|---|---|---|
| Record permission & identity checks in an authorized test environment | Executed A1–A3 human JWT/hierarchy, B device revision/rotation/revocation/rejection, C user audit, E Production `VerifyFull` TLS + WSS, F OpenAPI/Scalar, I (`16/16` Security, `62/63` Integration, `124/126` Unit). | **Partial** | Requires remediation approvals (`F01`, `F02`, `F06`, `F07`, `H01`), R01 Agent build repair (`CS0103`), and `StationMigrationTests` fixture repair. |
| Confirm sensitive values are excluded from collected logs | 12 synthetic canaries across 7 sinks: 0 hits in Console, Rolling File, DB Audit/Security, Bootstrap, Raw Properties, HTTP 500; 1 raw `Exception` hit (`K04-F05`); Axios `Authorization` confirmed on raw error objects (`K04-F04`). | **Partial** | Backend `ExceptionHandlingMiddleware` approval (`F05`), interactive CLI check (`K04-039`), and Chromium browser console verification (`K04-056`) once Chrome debug is enabled. |

**Proposed Phase 4 (Implementation — requires explicit approval before coding):**
1. Fix `AgentWorkerService.cs` (`R01`) and `StationMigrationTests` (`M01/M03/DB`).
2. Approve and implement `K04-F01` (human `is_active` / `token_version` revalidation & SignalR close), `K04-F02` (`ADMIN` grant ceiling & `SUPER_ADMIN` protection), `K04-F07` (transactional user-admin `AuditLog`), `K04-F06` (device `enrollment_revision` binding), and `K04-F05` / `K04-F04` log sanitization.
3. Re-run full unit, security, integration, TLS, and Chromium browser console regression suites.

**Suggested Jira comment:**
> K04 Phase 3 final local verification completed against isolated PostgreSQL 17.11 (plain + TLSv1.3 `VerifyFull`) on `Dev-kar` (`04fc5dd`): confirmed `SecurityTests` `16/16` pass and Production `VerifyFull` HTTPS/WSS + `/openapi`/`/scalar` `404` suppression when executed outside the sandbox; reproduced actionable security defects in human stale-JWT/SignalR revocation (`K04-F01`), `ADMIN`-to-`SUPER_ADMIN` escalation/deactivation (`K04-F02`), device enrollment-revision JWT binding (`K04-F06`), missing user-admin audit rows (`K04-F07`), raw exception message logging (`K04-F05`), and Axios `Authorization` header presence in legacy `console.error` objects (`K04-F04`). Scenario tally: `46 PASS, 7 FAIL, 5 BLOCKED, 2 NOT RUN`. Requesting Project Head and module-owner approval before implementing Phase 4 corrections.


---

## Phase 4A Stage 2 — K04-F05 sensitive exception logging correction

### Approval and opening baseline

The requester explicitly confirmed Backend Security and Project Head approval for Jira 1103, with the three files, allowlisted diagnostic fields, HTTP behavior, and test-first verification described below. The module owner is Backend Logging/Security and the Jira assignee is `karthik.vpjntech`.

The opening branch was `Dev-kar` at `04fc5dda77acef3567668f9a1ad0267a76029349`. The index was empty. The only opening worktree change was this report’s existing 129-line unstaged Phase 3 addendum. There were no Git-visible untracked paths. Both opening Git diff checks returned 0. The opening SHA-256 manifest covered 589 files, including 587 protected paths. The report’s opening SHA-256 was `0405CFCB283F8F53D64B8C9B2173BB5C70C52E0E2B91EA1D424122F7A5339262`, with 131,670 bytes, UTF-8 without BOM, and LF line endings. An exact backup of those bytes was kept in the disposable verification copy until prefix verification.

| Approved file | Action |
|---|---|
| `backend/GamingCafeApi/Middleware/ExceptionHandlingMiddleware.cs` | Modified the exception diagnostic event. |
| `Tests/BackendTests/ExceptionHandlingMiddlewareLoggingTests.cs` | Created one database-independent xUnit file covering 12 executable cases. |
| `Documentation/Verification/Task_1103_K04_Security_Verification.md` | Appended this evidence. |

### Root cause and correction

The original `LogError(ex, …)` overload sent the original object to Serilog, which retained it in `LogEvent.Exception`. The focused regression was added and run against the original middleware. The capture confirmed reference identity and the expected synthetic message match. The console and rolling-file sinks rendered the exception despite the generic message template.

The middleware now emits one Error event with operation `HttpRequest`, category `UnhandledException`, exact exception type from the six approved types or `Other`, a canonical recognized HTTP method or `Other`, status 500, and the existing server-generated correlation GUID. UTC is available from the Serilog event timestamp. The exception object, exception text and stack traces are excluded. The event also excludes route metadata, raw request paths, headers, query strings, bodies, and inbound trace IDs. The HTTP 500 response still contains `status`, the existing generic `message`, and `correlationId`. The behavioral cases verified successful responses, JWT challenges and authorization denials. The original catch and response-writing behavior also applies to cancellation and response-started cases.

### Focused security evidence

The before run exited 1 (3 passed, 9 failed, 0 skipped out of 12, VSTest 7.55 s). The failing cases reached the original logger and demonstrated a retained exception. The after run exited 0 (12 passed, 0 failed, 0 skipped, VSTest 5.07 s). One xUnit analyzer warning in the before build was corrected by using the predicate overload of `Assert.Single`.

The single-failure test covered 17 unique synthetic canaries representing 17 categories. It inspected three sinks (Serilog event capture, console, rolling file) and six views including the HTTP response. The scanner compared exact, URI-encoded, form-encoded and JSON-escaped forms. Raw exception inspection covered nested messages, a data entry and the custom property. Counts below are occurrences across the inspected views, so the same marker can count in multiple views. A separate concurrent test used eight additional unique message canaries. After correction all eight requests produced distinct correlation GUIDs with one matching Error event each, no cross-request matches, and no raw exception objects.

| Verification | Before | After |
|---|---|---|
| Raw `LogEvent.Exception` | Original object retained. 11 occurrences. | Null. 0 occurrences. |
| Structured properties | 0 occurrences. | 0 occurrences. |
| Rendered message | 0 occurrences. | 0 occurrences. |
| Original console output | 9 occurrences. | 0 occurrences. |
| Original rolling-file output | 9 occurrences. | 0 occurrences. |
| HTTP 500 response | 0 occurrences. Generic response. | 0 occurrences. Contract and correlation matched. |
| Safe diagnostic fields | Correlation GUID present. | Allowlisted properties and event timestamp verified. |
| Total unauthorized occurrences in single-failure capture | 29 | 0 |

Canary IDs: `Message`, `Inner`, `Nested`, `Data`, `CustomProperty`, `AccessToken`, `RefreshToken`, `Authorization`, `Password`, `DatabaseCredential`, `DeviceCredential`, `EnrollmentSecret`, `Query`, `Path`, `Body`, `Method`, `Trace`. The before raw exception matched `Message`, `Inner`, `Nested`, `Data`, `CustomProperty`, `AccessToken`, `RefreshToken`, `Password`, `DatabaseCredential`, `DeviceCredential`, and `EnrollmentSecret`, once each. Console and file each matched the same set except `Data` and `CustomProperty`.

| K04-F05 IDs | Automated evidence in `ExceptionHandlingMiddlewareLoggingTests` |
|---|---|
| T01, T02, T03 | `SensitiveInputsAreExcludedFromRawEventsAndOriginalOutputs` covers the message, inner and nested exceptions, data entry and custom property. |
| T04, T05, T06, T07, T08 | Same test covers JWT, password, database credential, device credential and query inputs, plus refresh token, authorization header, enrollment secret, path, body, method and trace. |
| T09, T10, T11, T12, T13, T14 | Same test inspects the raw exception, raw properties, rendered message, console, rolling file and HTTP response. |
| T15, T16, T17 | `ErrorEventAndResponseUseAllowlistedDiagnostics` checks event and response correlation, safe diagnostics and the existing 500 contract. |
| T18, T19 | `OrdinaryResponsesPassThroughWithoutAnErrorEvent` checks 200, JWT 401 challenge and JWT 403 forbid. Live Development host checks also returned 401, 403 and 200 for anonymous, STAFF and ADMIN. |
| T20 | `ConcurrentFailuresEmitOneIsolatedEventPerResponse` checks eight concurrent failures. |

### Build and regression results

Builds and tests ran in the disposable source copy. NuGet audit was disabled for the build-only restore invocations, which used the existing package cache. The commands below use the project paths from `GamingCafe.slnx`. Timings are either runner-reported test duration or elapsed time for the stated command.

| Verification | Command or evidence | Result |
|---|---|---|
| Focused before and after | `dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj --filter FullyQualifiedName~ExceptionHandlingMiddlewareLoggingTests` with detailed console logger. The after run used `--no-restore`. | Before 3 passed / 9 failed, exit 1, 7.55 s. After 12 passed / 0 failed, exit 0, 5.07 s. |
| Backend Debug | `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Debug --no-restore` | Exit 0, 0 warnings, 0 errors, 13.81 s. |
| Backend Release | Same API build with `-c Release --no-restore`. | Exit 0, 0 warnings, 0 errors, 8.72 s. |
| Backend unit and existing auth tests | `dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj --no-build --no-restore`, TRX capture. | 138 discovered/executed, 136 passed, 2 failed, 0 skipped, exit 1, 13 s. Includes 12 new passed cases. The existing inventory remained 124 passed and 2 failed. |
| Security | `dotnet test Tests/SecurityTests/GamingCafe.SecurityTests.csproj --no-build --no-restore`, TRX capture, Windows runner with loopback excluded from proxy routing. | 16 discovered/executed, 16 passed, 0 failed/skipped, exit 0, 17 s. The sandbox run reproduced 3 PKCS#12 import fixture failures. An initial Windows rerun timed out on the localhost HTTPS case. That targeted case and the final full Windows run passed after scoping proxy exclusions to loopback. |
| PostgreSQL integration | `dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -p:CustomAfterMicrosoftCommonTargets=<temporary overlay>`, TRX capture. Targeted retry with `--no-build --no-restore --filter FullyQualifiedName~RestrictedRole_SessionOrderingRequiresOnlyExplicitTablePrivileges`. | Initial 63 discovered/executed, 61 passed, 2 failed, 0 skipped, exit 1, 2m41s. The one role-provisioning case passed on retry, exit 0, 8 s. Final unique outcomes 62 passed, 1 failed, 0 skipped. 87 additional Agent-dependent cases were compile-blocked. |
| Development OpenAPI, Scalar and auth smoke | Live Kestrel, .NET HttpClient using direct loopback routing, separate migrated fixture. | Exit 0, 33.37 s. OpenAPI JSON, Scalar UI and script returned 200. Protected users and device acknowledgement declared Bearer security, and anonymous login omitted it. Users GET returned 401 / 403 / 200 for anonymous / STAFF / ADMIN. The initial smoke passed documentation checks and timed out during the protected-route checks. |
| Production OpenAPI and Scalar smoke | Live Kestrel over HTTPS and PostgreSQL `VerifyFull` under the Windows runner. OpenSSL used the temporary CA and verified the loopback IP SAN. | Exit 0, 8.82 s. HTTPS readiness 200 and both `/openapi/v1.json` and `/scalar/v1` returned 404. The initial Schannel curl client did not reach a successful readiness response. |
| Full solution Debug | `dotnet build GamingCafe.slnx -c Debug --artifacts-path <temporary output>` | Exit 1, 0 warnings, four pre-existing Agent CS0103 errors, 1m33.65s. |

Historical failures reproduced:

- `JwtAndAuthTests.AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules`, line 382, and `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers`, line 729. Both expected `ACKNOWLEDGED` calls to succeed and observed false. Owner: K03.
- `StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign`, line 307, expected 200 and observed 500. Owners: station integration and database.
- `AgentWorkerService.cs` CS0103 at 433:17 (`ack`), 437:88 (`acknowledgement`), 439:13 (`ack`), and 440:47 (`ack`). Owner: R01.
- The first PostgreSQL run produced SQLSTATE 42501 in `PackagedMigrationTests.RestrictedRole_SessionOrderingRequiresOnlyExplicitTablePrivileges` because the fixture creates a PostgreSQL role. The targeted rerun used the verified disposable cluster owner for that role-provisioning fixture only and passed. No new unresolved test failures remained.

The final unique outcomes for the three Phase 3 comparison suites were 214 passed and 3 failed across 217 cases, including 12 new passing focused cases. Against the existing inventory, the outcomes match Phase 3 at 202 passed and 3 failed. The 87 compile-blocked cases are outside executed totals.

The separate Production smoke cluster used PostgreSQL 17.11 at `127.0.0.1:49318`, an isolated temporary data directory, database `gcms_f05_tls` and non-superuser role `gcms_f05_tls_fixture`. SQL verified the database, address, port, role, version and TLS 1.3. `dotnet ef database update --project backend/GamingCafeApi/GamingCafe.Api.csproj --no-build` ran with isolated-only and expected-database guards and application-scoped `VerifyFull` trust. All 14 existing migrations were confirmed. The HTTPS smoke used explicit CA and IP SAN validation without trust-store modifications.

The PostgreSQL 17.11 Development cluster was isolated to `127.0.0.1:61353` with SCRAM, a verified temporary data directory and distinct `gcms_f05_integration`, `gcms_branch_stage1_test_f05` and `gcms_f05_smoke` databases. The fixture role `gcms_f05_fixture` was neither superuser nor role administrator, and held database creation permission for per-test fixtures. The cluster administrator was used only for provisioning. Server address, port, database, role and version were checked before use. The isolated-only migration guard was active and all 14 existing migrations ran in the integration and smoke databases. Host connection strings and the branch fixture connection were pinned to this cluster. No primary or shared databases were accessed.

The independently buildable integration run used a disposable MSBuild targets overlay to remove the Agent project reference and its four compile-blocked test files only. The overlay reused the same SignalR Client 10.0.15 dependency already supplied by the Agent reference. The original project and fixtures were preserved. The 87 compile-blocked cases are 63 in `DeviceFlowHttpTests.cs`, 2 in `IntegrationWorkflowTests.cs`, 6 in `ObservedLockRecoveryTests.cs`, and 16 in `PostgreSqlIntegrationTests.cs`.

### K04 scenario reconciliation and Jira acceptance

K04-038 moved from FAIL to PASS based on the direct reproduction and verified zero-occurrence result. Implementation approvals were confirmed and manual commit review is pending. The original inventory stays at 60. K04-060 remains failed because the broader regression gate still has unresolved failures.

| Status | Phase 3 | Phase 4A | Phase 4A scenario IDs |
|---|---:|---:|---|
| PASS | 46 | 47 | K04-001–008, 012, 017–038, 040–049, 052–054, 057–059 |
| FAIL | 7 | 6 | K04-009, 011, 013, 050, 055, 060 |
| BLOCKED | 5 | 5 | K04-010, 014–016, 056 |
| NOT RUN | 2 | 2 | K04-039, 051 |
| NOT APPLICABLE | 0 | 0 | None |
| Total | 60 | 60 | K04-001–060 |

| Jira criterion | Result and remaining work | Responsible owner and approval |
|---|---|---|
| Record permission and identity checks in an authorized test environment | Partial. Development protected-route status checks passed. Human JWT and SignalR revocation, grant hierarchy, enrollment revision binding, user administration audit, refresh and logout policy, and the broader regression gate remain open. | Auth/RBAC, K01/R01, Audit/DB, K03 and station integration owners. Project Head and responsible owner approvals are needed for future changes. |
| Confirm sensitive values are excluded from collected logs | Partial. K04-F05 passed for the middleware event and captured sinks. Legacy Axios error handling, Chromium verification, interactive bootstrap CLI failure output, and other unexercised log producers remain open. | Backend Logging/Security and frontend owner. Backend Security and Project Head approved this correction. Separate owners and the Project Head review any subsequent changes. |

Unresolved findings: K04-F01 human JWT and SignalR revocation, K04-F02 administrative hierarchy, K04-F04 frontend Axios diagnostics, K04-F06 device enrollment revision binding, K04-F07 user administration audit persistence, and K04-H01 refresh/logout policy.

### Integrity, cleanup and manual review

The final worktree comparison was scoped to the three approved files, with 587 protected paths checked against the opening SHA-256 manifest. The branch and HEAD stayed fixed and the index stayed empty. The existing report bytes were checked as an exact prefix against the external backup. Both disposable clusters were stopped and their loopback ports stopped responding before verification cleanup. The temporary source copy, databases, synthetic credentials, certificates, captured logs and test outputs were removed after prefix verification. No customer data or physical devices were involved.

Suggested manual commit message: `fix(security): exclude sensitive exceptions from middleware logs`.

Suggested Jira comment: K04 Phase 4A verified K04-F05 on Dev-kar. The original middleware leaked 29 synthetic occurrences across the raw exception and two rendered sinks. The correction emitted one allowlisted Error event per failed request, and all focused tests passed with zero canary occurrences and the existing response contract preserved. K04-038 passed and the 60-scenario matrix is 47 passed, 6 failed, 5 blocked and 2 not run. The broader gate and sensitive-logging acceptance remain open. Please review the three scoped files for manual commit.

Manual review pending: Backend Logging/Security and Project Head review of this evidence and the three-file diff. No Git staging, commit, push, or Jira update occurred.


---

## Phase 4B — Human JWT Invalidation and SignalR Authorization Verification (`K04-F01`)

- **Branch / HEAD:** `Dev-kar` @ `51bdf8bc90adc1b53b1024ae230680d3d90cbf45` (`51bdf8b`).
- **Authorized Scope:** Plan-approved Phase 4B implementation (`implementation_plan.md` approved `2026-12-09T12:40:15+05:30`), strictly scoped to `K04-F01` human JWT invalidation and SignalR authorization across the approved allowlist (`26` modified/added repository files total; `Services/Services.cs` and un-allowlisted `PackagedMigrationTests.cs` unmodified).
- **Isolated Verification Environment:** Dedicated disposable PostgreSQL `17.11` daemon on `127.0.0.1:59509` with separate owner (`gcms_p4b_owner`) and restricted runtime application role (`gcms_p4b_app`, `NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION`). `gaming_cafe_db` was never accessed.

### Implementation Summary

1. **Durable Human Security Revision & PostgreSQL Triggers:** Added `users.security_revision` (`bigint NOT NULL DEFAULT 1`) via EF Core migration `20261209180000_HumanSecurityRevision`, with PostgreSQL triggers advancing `security_revision` atomically on `users.is_active` changes (`BEFORE UPDATE`, rejecting external non-trigger bumps), `user_roles` (`INSERT`/`UPDATE`/`DELETE`), `role_permissions` (`INSERT`/`UPDATE`/`DELETE`), and `roles.code` updates. `JwtTokenService.GenerateUserToken` emits the `"security_revision"` claim and `UserRepository` preserves AsNoTracking reads / non-Npgsql fallback behavior.
2. **Authoritative Human JWT Validation (`HumanAuthorization` + `Program.cs`):** `OnTokenValidated` validates human principals (`token_type == "user"` and non-device) against current PostgreSQL `users` (`IsActive`, `SecurityRevision`) and projects authoritative DB `Roles` and `Permissions` onto `ClaimsPrincipal`. Invalid/stale human JWTs and unavailable database lookups fail closed (`401`); valid current identities lacking endpoint permissions receive `403`. No legacy-token compatibility bypass exists.
3. **SignalR Connection, Invocation, Outbound Delivery & Idle Revalidation:** `AgentHub.InitializeConnectionAsync`, `HumanAccessHubFilter`, `HumanDashboardLifetimeManager` (`HubLifetimeManager<AgentHub>` wrapper), and `HumanConnectionRevalidationService` (`5`-second `PeriodicTimer` sweep) enforce authoritative human state at connection setup, protected hub method invocation, outbound `"AdminDashboard"` / `SendAll*` / `SendConnection*` / `SendUser*` deliveries, and idle connections without disrupting Device groups or Agent authentication.

### Test-First Red-to-Green & Focused Verification Evidence

| Check | Pre-Fix Red Baseline (`51bdf8b`) | Post-Fix Green Evidence |
|---|---|---|
| `HumanAuthorizationTests.GenerateUserToken_EmitsHumanSecurityRevisionClaim` | **FAIL** — `"security_revision"` claim `<null>` (`gcms_p4b_red` / unit test). | **PASS** — Verified claim emitted as integer `>= 1`; expanded `HumanAuthorizationTests` (`5/5` passed) covers malformed/missing/device claims, authoritative role/permission claim replacement, reactivation permanent invalidation, DB-failure fail-closed `401`/dashboard lookup, hub filter abort, and idle revalidation service lifecycle. |
| `HumanJwtRevocationTests` (restricted runtime role `gcms_p4b_app` on `gcms_p4b_verify`) | **FAIL** — `CommittedDeactivationAndDowngradeRevokeHumanHttpAndDashboardAccess` observed `(OK, NotFound, 0, OK, True, True, True)` instead of `(Unauthorized, Unauthorized, 0, Unauthorized, False, False, False)`. | **PASS (`5/5` passed, `42.08s`)** — Verified multi-host (`hostA`/`hostB`) revocation, permanent invalidation across reactivation/role restoration/`role_permissions` add-remove (`401` pre/post restore, fresh login `200`, lacking role `403`, `/api/health/ready` `200`, active Device SignalR unaffected), idle SignalR 5s sweep closure + hub invocation rejection + host restart rejection (`7s` total test runtime), 6 concurrent trigger updates with zero lost increments + rollback preservation (`3s`), and scratch-schema `HumanSecurityRevision` `Up()`/`Down()`/re-`Up()` preservation (`395ms`). |

### Regression Suites & Smoke Checks

| Suite / Check | Scope / Command | Observed Result |
|---|---|---|
| API Debug & Release builds | `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Debug` and `-c Release` | **PASS** (`0` warnings, `0` errors; `5.43s` Debug, `37.37s` Release). |
| Backend unit tests | `dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj` | **141 Passed, 2 Failed, 0 Skipped (`143` total, `19s`)** — `+5` new passing `HumanAuthorizationTests`; same 2 pre-existing K03 `ACKNOWLEDGED` failures (`JwtAndAuthTests` L382, `SessionPricingAndLifecycleTests` L729). |
| Security tests | `dotnet test Tests/SecurityTests/GamingCafe.SecurityTests.csproj` | **16 Passed, 0 Failed, 0 Skipped (`16` total, `14s`)**. |
| PostgreSQL integration (parallel default, `gcms_p4b_int_full`, overlay `integration_no_agent.targets`) | `dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj` | **59 Passed, 9 Failed, 0 Skipped (`68` total)** — before isolating `HumanJwtRevocationTests` shared `"ADMIN"` role mutation onto a test-specific role (`K04P_*`/`K04C_*`) and before serializing collection runs (`system_settings_pkey` / shared timeout concurrency races + 1 pre-existing `StationMigrationTests` L307 + 4 un-allowlisted `PackagedMigrationTests`). |
| PostgreSQL integration (sequential `-- xUnit.ParallelizeTestCollections=false`, `gcms_p4b_int_seq`, isolated role fix) | `dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj -- xUnit.ParallelizeTestCollections=false` | **63 Passed, 5 Failed, 0 Skipped (`68` total, `4m52s`)** — All `HumanJwtRevocationTests` (`5/5`) and all `12` conditional fixture updates passed (`63/63` excluding pre-existing/un-allowlisted blockers). The 5 failures are: (1) pre-existing `StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign` L317 (`InternalServerError` on unmigrated `device_session_revisions`), and (2–5) 4 un-allowlisted `PackagedMigrationTests` (`Upgrade_AdoptsPreviouslyAppliedSqlWithoutChangingStationAssignments`, `Upgrade_PreservesInitialHistoryAndBackfillsExistingRows`, `FreshInstall_UsesPackagedSchemaAndApprovalTrigger`, `Upgrade_AdoptsScriptOnlyDatabaseWithoutCreatingDuplicateRows`) failing ONLY on expected hardcoded 14-migration array equality (`pos 14` now contains `"20261209180000_HumanSecurityRevision"`). `Tests/IntegrationTests/PackagedMigrationTests.cs` was preserved unmodified per allowlist rules and requires owner/allowlist approval to update its expected migration list. |
| Development OpenAPI & Scalar smoke | Live Kestrel on `127.0.0.1:59519` against `gcms_p4b_verify` as `gcms_p4b_app` | **PASS** — `/api/health/live` `200`, `/openapi/v1.json` `200` (`155,379` bytes), `/scalar/v1` `200` (`630` bytes), anonymous `/api/auth/me` `401`, zero background-service DB errors. |
| Full solution Debug build | `dotnet build GamingCafe.slnx -c Debug` | **FAIL (pre-existing R01 only)** — `4` pre-existing CS0103 errors in `AgentWorkerService.cs` (`433`, `437`, `439`, `440`), `0` warnings. |

### K04 Scenario Reconciliation (`K04-001`–`K04-060`)

- `K04-011`, `K04-013`, and `K04-055` moved from **FAIL -> PASS** based on multi-host HTTP + SignalR revocation, reactivation/restoration/permission permanent invalidation, and 5-second idle revalidation evidence.
- Updated 60-scenario totals: **50 PASS (`83.33%`)**, **3 FAIL** (`K04-009`, `K04-050`, `K04-060`), **5 BLOCKED** (`K04-010`, `K04-014–016`, `K04-056`), **2 NOT RUN** (`K04-039`, `K04-051`).

### Integrity, Changed Files & Manual Review

- **Protected File Integrity:** `223/223` protected paths from the opening SHA-256 manifest (`591` total indexed entries) had **0** modifications; exact opening `147,596`-byte prefix of `Documentation/Verification/Task_1103_K04_Security_Verification.md` preserved (`SHA-256: B629DE6E989635A1CD98651608D402C01ED39F39DDE4883076AAD3A8FAF20928`).
- **Scoped Change Inventory (`26` repository files total):**
  - Existing production (`6`): `backend/GamingCafeApi/Models/Entities.cs`, `backend/GamingCafeApi/Data/GamingCafeDbContext.cs`, `backend/GamingCafeApi/Authentication/JwtTokenService.cs`, `backend/GamingCafeApi/Repositories/Repositories.cs`, `backend/GamingCafeApi/Hubs/AgentHub.cs`, `backend/GamingCafeApi/Program.cs`.
  - New production & migration (`5`): `backend/GamingCafeApi/Authentication/HumanAuthorization.cs`, `backend/GamingCafeApi/Hubs/HumanAccessHubFilter.cs`, `backend/GamingCafeApi/Hubs/HumanDashboardLifetimeManager.cs`, `backend/GamingCafeApi/Hubs/HumanConnectionRevalidationService.cs`, `backend/GamingCafeApi/Data/Migrations/20261209180000_HumanSecurityRevision.cs`.
  - Tests (`14`): `Tests/BackendTests/HumanAuthorizationTests.cs`, `Tests/IntegrationTests/HumanJwtRevocationTests.cs`, and `12` allowlisted conditional fixtures (`IntegrationTestUser.cs`, `AdminSessionSnapshotTests.cs`, `DeviceFlowHttpTests.cs`, `K01DeviceLifecycleTests.cs`, `K01LayoutTests.cs`, `ObservedLockRecoveryTests.cs`, `PostgreSqlIntegrationTests.cs`, `SessionCompletionLockTests.cs`, `SessionManagerHttpTests.cs`, `SessionOperationIdempotencyTests.cs`, `StationMigrationTests.cs`, `TenAgentConcurrencyTests.cs`).
  - Verification report (`1`): `Documentation/Verification/Task_1103_K04_Security_Verification.md`.
- **Remaining Blockers / Next Manual Actions:**
  1. Approval to update un-allowlisted `Tests/IntegrationTests/PackagedMigrationTests.cs` (`14 -> 15` expected migration IDs to include `"20261209180000_HumanSecurityRevision"`).
  2. Stakeholder/Database Owner review of `20261209180000_HumanSecurityRevision.cs` and manual commit review (no `git add`, `git commit`, `git push`, or Jira transition executed).

---

## Phase 4B.1 — Packaged Migration Inventory Regression Correction & Final Verification

- **Branch / HEAD:** `Dev-kar` @ `51bdf8bc90adc1b53b1024ae230680d3d90cbf45` (`51bdf8b`).
- **Approved Scope Expansion:** User-approved `implementation_plan.md` Section 8 authorizing updates ONLY to `Tests/IntegrationTests/PackagedMigrationTests.cs` (`HumanSecurityRevision` constant and ordered migration arrays at lines `377` and `521`) and append-only evidence in `Documentation/Verification/Task_1103_K04_Security_Verification.md`. All `26` uncommitted Phase 4B baseline files remained untouched relative to the Phase 4B.1 opening manifest.
- **Isolated Verification Environment:** Dedicated disposable PostgreSQL `17.11` cluster on `127.0.0.1:59529` with SCRAM authentication, owner role `gcms_p4b1_owner`, restricted application role `gcms_p4b1_app` (`NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION`), isolated databases (`gcms_p4b1_template`, `gcms_branch_stage1_test_p4b1`, `gcms_p4b1_sec`, `gcms_p4b1_focused`, `gcms_p4b1_int_par`, `gcms_p4b1_int_seq`), and zero access to `gaming_cafe_db`.

### Root Cause & Migration Inventory Correction (`Tests/IntegrationTests/PackagedMigrationTests.cs`)

- **Reproduced Pre-Fix Failures (`task-2121`):** On unmodified `PackagedMigrationTests.cs`, all four migration inventory checks failed at index `14` because EF Core discovered and applied the valid 15th migration `20261209180000_HumanSecurityRevision` (`6,721` bytes) after `20261207140000_SessionInvoiceFinalization`, whereas lines `377` and `521` compared `GetAppliedMigrationsAsync()` against the hardcoded 14-migration constant array (`33–46`):
  1. `PackagedMigrationTests.FreshInstall_UsesPackagedSchemaAndApprovalTrigger` (`PackagedMigrationTests.cs:377`)
  2. `PackagedMigrationTests.Upgrade_PreservesInitialHistoryAndBackfillsExistingRows` (`PackagedMigrationTests.cs:467` → `521`)
  3. `PackagedMigrationTests.Upgrade_AdoptsPreviouslyAppliedSqlWithoutChangingStationAssignments` (`PackagedMigrationTests.cs:470` → `521`)
  4. `PackagedMigrationTests.Upgrade_AdoptsScriptOnlyDatabaseWithoutCreatingDuplicateRows` (`PackagedMigrationTests.cs:473–474` → `521`)
  - Note: Under SCRAM-SHA-256 authentication, test connection strings that clone `db.Database.GetDbConnection().ConnectionString` (`ExtensionCrossingExpiry_UsesLifecycleServicesAndPreservesPaidLedger`, `DeviceRevision_ConcurrentTransactionsSerializeUntilCommit`) also require `Persist Security Info=true` in test environment variables so Npgsql retains credentials across secondary connections.
- **Before-and-After Update:** Added `private const string HumanSecurityRevision = "20261209180000_HumanSecurityRevision";` and appended `HumanSecurityRevision` at the end of both ordered expectation arrays (`14` → `15` chronological identifiers) on lines `377` and `521`, preserving all schema constraints, trigger checks, data checks, and `GetPendingMigrationsAsync()` assertions.
- **Migration Discovery, Column Metadata & Rollback (`task-2114`, `task-2138`):** `dotnet ef database update` applied all `15` migrations in exact chronological order (`20261202120000_InitialPostgreSqlSchema` through `20261209180000_HumanSecurityRevision`), creating `users.security_revision bigint NOT NULL DEFAULT 1` and all `4` triggers (`trg_users_advance_security_revision`, `trg_user_roles_advance_security_revision`, `trg_role_permissions_advance_security_revision`, `trg_roles_advance_security_revision`). Isolated `dotnet ef database update 20261207140000_SessionInvoiceFinalization` followed by reapplication preserved seeded `users` and `user_roles` rows (`users_preserved = 2`, `sec_col_after_down = 0`, restored cleanly on re-`Up`).

### Additional Trigger & Shared-Role Security Verification (Restricted `gcms_p4b1_app`, `task-2138` / `task-2143`)

- **Trigger Tamper-Resistance:** Direct SQL `UPDATE users SET security_revision = 1` and `SET security_revision = security_revision - 1` executed as restricted role `gcms_p4b1_app` left `security_revision` unchanged (`1` stayed `1`, and `2` stayed `2` on `p4b1-user-b`), confirming external reset/reuse attempts fail cleanly.
- **Shared-Role Permission Bump & Activation Monotonicity:** Executing `INSERT INTO role_permissions` on shared role `P4B1_SHARED` as restricted role `gcms_p4b1_app` atomically incremented `security_revision` from `1` → `2` for both `p4b1-user-a` and `p4b1-user-b`, and `is_active` toggle (`false` → `true`) advanced `p4b1-user-a` monotonically (`2` → `4`).

### Focused, Regression & Smoke Verification Results

| Check / Suite | Execution Parameters | Observed Result |
|---|---|---|
| `PackagedMigrationTests` (post-fix) | `integration_no_agent.targets`, `Persist Security Info=true` | **13 Passed, 0 Failed (`13` total, `1m50s`)** |
| Focused Phase 4A + 4B Unit (`HumanAuthorizationTests` + `ExceptionHandlingMiddlewareLoggingTests`) | `--no-build --filter "FullyQualifiedName~HumanAuthorizationTests\|ExceptionHandlingMiddlewareLoggingTests"` | **17 Passed, 0 Failed (`17` total: `5` Phase 4B + `12` Phase 4A, `10.44s`)** |
| Focused Phase 4B Integration (`HumanJwtRevocationTests`) | Restricted role `gcms_p4b1_app` on `gcms_p4b1_focused` | **5 Passed, 0 Failed (`5` total, `58s`)** |
| API Debug & Release Builds | `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Debug` / `-c Release` | **PASS** (`0` warnings, `0` errors; `4.72s` Debug, `4.75s` Release) |
| Backend Unit (`GamingCafe.Api.Tests`) | Full suite | **141 Passed, 2 Failed (`143` total, `14s`)** — historical K03 failures only (`JwtAndAuthTests:382`, `SessionPricingAndLifecycleTests:729`) |
| Security Suite (`GamingCafe.SecurityTests`) | Full suite | **16 Passed, 0 Failed (`16` total, `13s`)** |
| PostgreSQL Integration — Normal Parallel (`GamingCafe.IntegrationTests`) | `integration_no_agent.targets`, `gcms_p4b1_int_par` | **65 Passed, 3 Failed (`68` total, `3m18s`)** — historical `StationMigrationTests:317`, plus `2` cross-collection concurrency races on shared DB (`SessionOperationIdempotencyTests.ConflictingConcurrentStartsHaveOneWinner` `system_settings_pkey`, `K01DeviceLifecycleTests.RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` 40s wait timeout). `PackagedMigrationTests` (`13/13`) and `HumanJwtRevocationTests` (`5/5`) passed in parallel mode. |
| PostgreSQL Integration — Sequential Collections (`GamingCafe.IntegrationTests`) | `integration_no_agent.targets`, `-- xUnit.ParallelizeTestCollections=false`, `gcms_p4b1_int_seq` | **67 Passed, 1 Failed (`68` total, `5m12s`)** — sole failure is historical `StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign:317` (`InternalServerError`). |
| Combined Independent Regression (`Api.Tests` + `SecurityTests` + Sequential `IntegrationTests`) | Non-overlapping counts (`143 + 16 + 68`) | **224 Passed, 3 Historical Failures (`227` total, `98.68%` pass rate)** |
| Development Health / OpenAPI / Scalar Smoke | Live Kestrel `127.0.0.1:59531` on `gcms_p4b1_sec` as `gcms_p4b1_app` | **PASS** — `/api/health/ready` `200`, `/openapi/v1.json` `200` (`155,379` bytes), `/scalar/v1` `200` (`630` bytes), anonymous `/api/auth/me` `401`. |
| Full Solution Debug (`GamingCafe.slnx`) | `dotnet build GamingCafe.slnx -c Debug` | **FAIL (historical R01 only)** — `4` CS0103 errors in `AgentWorkerService.cs` (`433`, `437`, `439`, `440`), `0` warnings. |

### Limitations, Exclusions & Remaining Blockers

- **Temporary Agent Overlay Disclosure:** `integration_no_agent.targets` excluded `GamingCafe.ClientAgent.csproj` and `87` Agent-dependent integration tests (`DeviceFlowHttpTests.cs`, `IntegrationWorkflowTests.cs`, `ObservedLockRecoveryTests.cs`, `PostgreSqlIntegrationTests.cs`) due to pre-existing R01 `AgentWorkerService.cs` compilation errors. Excluded tests are omitted from executed counts.
- **Parallel vs Serial Integration Execution:** Normal parallel collection mode hit `2` pre-existing cross-collection contention failures on shared settings/timeout fixtures (`65/68` vs `67/68` sequential); `xUnit.ParallelizeTestCollections` remains unchanged in repository configuration.
- **Production HTTPS/WSS & OpenAPI Check:** Not re-executed in Phase 4B.1 (Production `/openapi/v1.json` `404` / `/scalar/v1` `404` and TLS `VerifyFull` were last verified in Phase 4A, where Npgsql Windows Schannel `0x8009030E` remained documented).
- **Remaining Security Findings (Unchanged from Phase 4B):** Original K04 60-scenario matrix stands at **50 PASS (`83.33%`)**, **3 FAIL** (`K04-009` role hierarchy, `K04-050` user-admin audit, `K04-060` broader gate), **5 BLOCKED** (`K04-010`, `K04-014–016`, `K04-056`), **2 NOT RUN** (`K04-039`, `K04-051`). Historical unit/integration/Agent failures (`JwtAndAuthTests:382`, `SessionPricingAndLifecycleTests:729`, `StationMigrationTests:317`, `AgentWorkerService.cs` CS0103) remain untouched per protected scope.

### Integrity, Cleanup & Review Readiness

- **Phase 4B.1 Manifest Verification:** All `597` paths in the Phase 4B.1 opening SHA-256 manifest remained intact except `Tests/IntegrationTests/PackagedMigrationTests.cs` and append-only `Documentation/Verification/Task_1103_K04_Security_Verification.md` (with the `157,374`-byte prefix verified exact).
- **Review Requirements:** Database Owner review of `20261209180000_HumanSecurityRevision.cs` and `PackagedMigrationTests.cs` (`14` → `15`), plus Project Head / stakeholder sign-off for manual commit. No Git staging, commit, push, or Jira update was performed.
- **Recommended Combined Phase 4B Manual Commit Message:** `fix(auth): enforce human security revision and SignalR revocation`


---

## Pre-Phase 4C integration checkpoint — 9 December 2026

**Status:** Local reconciliation is in the working tree. Integrated verification is blocked by an upstream compilation error in a protected shared DTO. The merge remains in progress for review.

### Authorization, merge and scope

The requester approved the exact pinned local merge, five-file reconciliation scope and isolated verification, replacing the earlier task-specific all-owner pre-merge gate. This is developer authorization for this isolated activity. No organizational owner sign-off was recorded. Shared DTO, Agent, production behavior and scope-expansion approvals remain separate.

- Worktree `C:\Users\Personal\Desktop\project\gaming\GCMS-K04-Integration` on `integration/Dev-kar-K04-Phase4C-baseline`.
- Merge parents `0b97940aff7ffa0e8b506b01db9c579d23e4e517` (`HEAD`) and `8ac892e32aa8c941824bd8633238fc5b90c37087` (`MERGE_HEAD`). Common base `04fc5dda77acef3567668f9a1ad0267a76029349`. The pinned target contains the locally inspected upstream `726700881f8df7904049507e920719b3f899cfb5`. Live remote freshness was outside scope.
- `git -C 'C:\Users\Personal\Desktop\project\gaming\GCMS-K04-Integration' merge --no-commit --no-ff 8ac892e32aa8c941824bd8633238fc5b90c37087` exited 1 with the two anticipated textual conflicts. Git staged 150 automatically integrated paths (84 added, 61 modified, 5 deleted). The two unmerged paths are listed below. The hand edits are unstaged and conflict files still have unmerged index entries for the manual staging checkpoint. The cached diff check flagged whitespace in upstream documentation, evidence and SQL. Those upstream files were kept as supplied.

| Manual path | Reconciliation |
|---|---|
| `Tests/IntegrationTests/PackagedMigrationTests.cs` | Resolved the textual conflict by retaining all 18 full migration IDs in both ordered assertions and keeping the existing schema, trigger, pending-migration and data assertions. |
| `Tests/IntegrationTests/StationMigrationTests.cs` | Resolved the textual conflict by retaining the persisted ADMIN mapping and upstream tax percentage and method. |
| `Tests/IntegrationTests/AdminSessionSnapshotTests.cs` | Restored the provisioning identity check and placed the upstream tax settings inside the verified isolated fixture with the existing ADMIN-role attachment. |
| `Tests/IntegrationTests/InMemoryDevModeAuthTests.cs` | Switched the fallback-key test to a persisted active synthetic user and used its stored roles and permissions to issue the token. |
| `Documentation/Verification/Task_1103_K04_Security_Verification.md` | Appended this checkpoint. |

Read-only source review found the merged JWT authority check, human and device SignalR filters, idle revalidation service, outbound lifetime manager, and EF security-revision mapping and repository fallback in place. `Program.cs` still seeds the default in-memory account when `useInMemory` is enabled. Production rejects this mode, but the seed branch does not itself require `IsDevelopment()`. Backend Security and the feature owner should resolve the discrepancy between the comment and the actual non-Production behavior. No production source policy was changed.

### Integrated migration inventory from source

- `20261202120000_InitialPostgreSqlSchema`
- `20261203120000_BranchFoundation`
- `20261203120000_PricingSnapshotAndQuotes`
- `20261203121000_StationFoundation`
- `20261203122000_EnrollmentRevision`
- `20261203170000_K01LayoutsAndTelemetry`
- `20261203202951_BusinessModulesAndArenaActions`
- `20261204190000_CommandLifecycle`
- `20261204200000_CommandObservation`
- `20261206160000_SessionRevision`
- `20261206170000_DeviceSessionRevision`
- `20261206180000_SessionTransferEvent`
- `20261207120000_SessionOperationIdempotency`
- `20261207130000_DurableSessionCompletionLock`
- `20261207140000_SessionInvoiceFinalization`
- `20261208100000_SessionEventTypesUnion`
- `20261208120000_SessionFinalInvoices`
- `20261209180000_HumanSecurityRevision`

The 18 full IDs are distinct, including the two with the `20261203120000` prefix. Both checked-in upgrade SQL files end at `SessionInvoiceFinalization`; release packaging generates SQL from EF. Generated release SQL and the three migration paths remain unverified because the integrated solution cannot compile.

### Build, tests and remaining evidence

`dotnet build GamingCafe.slnx -c Debug -p:NuGetAudit=false --ignore-failed-sources` restored the solution packages, then exited 1 after 53.55 seconds, with zero warnings and one error. `client/GamingCafeClientShared/DTOs/SharedDtos.cs:280` reports `CS0102` because `SessionRateDto` declares `Description` twice. The integrated file is identical to the pinned upstream file. The earlier inspected upstream `Dev-kar` has one `Description`, and the pinned target adds a second identical declaration. Shared DTO edits are outside the five-file scope. The proposed targeted correction is to retain the existing declaration and remove only the duplicate from `SessionRateDto`, subject to the Shared DTO owner and scope approval.

Backend and full Release builds, focused security and fixture tests, normal parallel and sequential regressions, all three PostgreSQL migration paths, Development and Production-configured smoke tests, and Agent compilation and test execution were not reached. The 87 previously excluded Agent-dependent cases remain unexecuted in this integration. The Phase 4B.1 matrix of 50 PASS, 3 FAIL, 5 BLOCKED and 2 NOT RUN remains historical evidence across the same 60 scenarios. This run established no new runtime classifications.

Read-only investigation found that `ConflictingConcurrentStartsHaveOneWinner` and other collections set the same `billing.tax_percent` and `billing.tax_method` settings. `SystemSettingsRepository.SetSettingValueAsync` uses a read-before-insert path that can contend on the primary key when a key is absent. The K01 case still uses a 40-second offline wait, and `DeviceFlowHttpTests` can change `heartbeat_timeout_seconds` in its fixture. These are leads for isolated sequential and parallel comparison. Neither failure was reproduced in this checkpoint.

PostgreSQL 17.11 setup used a new SCRAM-only cluster on `127.0.0.1:62506`, an independent temporary data directory and `gcms_k04_owner`. The runner verified the provisioner's database, role, address, port, server version and actual data directory, then created eight empty disposable targets. No application host, migrations or tests used these targets. The cluster was stopped, its port no longer responded and the temporary cluster directory was removed. No primary or shared database was accessed.

The original `Dev-kar` worktree remained clean at `0b97940aff7ffa0e8b506b01db9c579d23e4e517` with matching index and report hashes. `backup/Dev-kar-K04-Phase4B-20261209` remained at `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `backup/Dev-kar-before-merge` remained at `9066f3cee59feba29bf5ee0de2d14b1a8f65e9ec`. No manual corrections were staged. The manual integration commit checkpoint is pending verification and reviewer decisions.


---

## Shared DTO compilation correction checkpoint — 9 December 2026

The integration is still open on `integration/Dev-kar-K04-Phase4C-baseline` with `HEAD` `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `MERGE_HEAD` `8ac892e32aa8c941824bd8633238fc5b90c37087`. The requester authorized removal of the redundant declaration as the sixth manual path. The local policy review identified no separate mandatory owner sign-off for this one-line, contract-preserving correction. No separate Shared DTO owner approval is recorded.

The protected local commit had no `SessionRateDto.Description`, the inspected upstream `726700881f8df7904049507e920719b3f899cfb5` had one, and the pinned upstream had two. Before correction the integrated DTO matched pinned upstream. Both declarations were identical nullable `string` public auto-properties with public getters and setters, no initializer, and no XML documentation, validation or serialization attributes. The fix removed only the declaration added beside `Name` and retained the earlier declaration beside `IsActive`. The backend pricing admin mapping and the frontend optional nullable `description` field remain compatible by source inspection. No Agent or WPF consumer uses `SessionRateDto`. No API runtime contract test was run.

All commands used the existing package restore in the integration worktree. The pre-correction full Debug build failed with `CS0102` at `SharedDtos.cs:280`. The correction removed that error.

| Command | Exit | Warnings | Errors | Elapsed seconds |
|---|---:|---:|---:|---:|
| `dotnet build client/GamingCafeClientShared/GamingCafe.Shared.csproj -c Debug --no-restore` | 0 | 0 | 0 | 3.45 |
| `dotnet build client/GamingCafeClientShared/GamingCafe.Shared.csproj -c Release --no-restore` | 0 | 0 | 0 | 6.28 |
| `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Debug --no-restore` | 1 | 0 | 2 | 14.69 |
| `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Release --no-restore` | 1 | 0 | 2 | 8.85 |
| `dotnet build GamingCafe.slnx -c Debug --no-restore` | 1 | 0 | 2 | 33.28 |
| `dotnet build GamingCafe.slnx -c Release --no-restore` | 1 | 0 | 2 | 28.43 |

Both full solution attempts compiled `GamingCafe.ClientAgent`, `GamingCafe.LockScreen`, `GamingCafe.AgentSetup`, and `GamingCafe.Agent.Tests`. The four historical Agent `CS0103` errors did not recur. No test suite ran, and the 87 previously excluded Agent-dependent integration cases remain unexecuted because the integration assembly depends on the API build.

The new blocking errors are `CS0535` in `backend/GamingCafeApi/Services/Services.cs`. `PricingEngine` implements `CalculateSessionPriceAsync` with an optional `rateId`, while `IPricingEngine` lacks it. `GamingSessionService` and `IGamingSessionService` have the same mismatch for `CalculatePriceAsync`. Both mismatches are present in the pinned upstream source. Source inspection also found duplicate `Description = r.Description` in the pinned `GetRatesAsync` initializer. The backend compiler has only reported the two interface errors so far. The backend `StubSessionService` in `Tests/BackendTests/BusinessModulesTests.cs` still implements the old signature. Proposed scope for the responsible owners: align the two interface signatures with the existing optional rate-selection implementation, retain one rate description assignment in `Services.cs`, and align the existing test stub signature. Both files are outside the current edit scope.

The three PostgreSQL migration paths, generated release SQL, focused and full regressions, comparison of the parallel failures, and runtime smoke tests remain pending. No PostgreSQL cluster or database was created or accessed during this correction. The 60-scenario matrix has no new runtime evidence. Its previous 50 PASS, 3 FAIL, 5 BLOCKED and 2 NOT RUN remain historical. The DTO correction is unstaged and the manual integration commit review is still pending verification.


---

## Pricing interface compatibility checkpoint — 9 December 2026

The integration remains open with `HEAD` `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `MERGE_HEAD` `8ac892e32aa8c941824bd8633238fc5b90c37087`. The requester granted scoped developer authorization for compatibility work in `backend/GamingCafeApi/Services/Services.cs` and `Tests/BackendTests/BusinessModulesTests.cs`. No separate owner sign-off was presented or recorded. No locally documented rule requiring additional approval for this exact compatibility patch was found in the prior policy review. The historical DTO correction and existing fixture edits were preserved.

Both `CS0535` errors came from pinned upstream. The pricing and session implementations and the `SessionsController` call site already accepted or passed the final optional `Guid? rateId = null` argument, but `IPricingEngine` and `IGamingSessionService` omitted it. The inspected earlier upstream tip did not pass the argument. The correction adds that same final optional parameter to both interfaces, after the existing cancellation token, and aligns the `BusinessModulesTests` stub while preserving its existing `NotImplementedException`. The `PackagedMigrationTests` pricing test double already matched. The two `Description = r.Description` assignments in `GetRatesAsync` were identical. The first was removed and the earlier mapping retained. There are no changes to calculations, validation, routes, DTOs, or dependency injection from this compatibility patch. Existing callers can still omit `rateId` and explicit callers retain the existing implementation path. Runtime business behavior remains unverified.

| Command | Exit | Warnings | Errors | Elapsed seconds |
|---|---:|---:|---:|---:|
| `dotnet build client/GamingCafeClientShared/GamingCafe.Shared.csproj -c Debug --no-restore` | 0 | 0 | 0 | 2.75 |
| `dotnet build client/GamingCafeClientShared/GamingCafe.Shared.csproj -c Release --no-restore` | 0 | 0 | 0 | 2.09 |
| `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Debug --no-restore` | 1 | 0 | 33 | 7.61 |
| `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Release --no-restore` | 1 | 0 | 33 | 7.64 |
| `dotnet build client/GamingCafeClientAgent/GamingCafe.ClientAgent.csproj -c Debug --no-restore` | 0 | 0 | 0 | 3.34 |
| `dotnet build client/GamingCafeClientAgent/GamingCafe.ClientAgent.csproj -c Release --no-restore` | 0 | 0 | 0 | 3.56 |
| `dotnet build GamingCafe.slnx -c Debug --no-restore` | 1 | 0 | 33 | 26.18 |
| `dotnet build GamingCafe.slnx -c Release --no-restore` | 1 | 0 | 33 | 11.13 |

Neither pricing `CS0535` diagnostic recurred. The backend compiler did not report a duplicate initializer, and the four historical Agent `CS0103` errors did not recur. Both Agent builds succeeded. The backend and solution builds failed at the following additional errors. The pinned upstream objects contain each underlying issue.

- `Services.cs:1586` reports one `CS0103`: `GamingSessionService` assigns `configuration` to `_configuration` without a constructor parameter. Read-only search found no use of that field beyond the declaration and assignment in the pinned implementation.
- `BillingService.cs` reports 26 `CS0103` and four `CS1503` diagnostics. Invoice filtering uses parameter names absent from `ListInvoicesAsync`. Cash confirm and refund carry receipt handling and transaction commit/rollback code without the declarations or argument flow those paths need. The four string-search conversion diagnostics occur in the same filter block after the missing `search` declaration.
- `BillingController.cs:29` and `:87` report two `CS1501` diagnostics. The controller passes the upstream filter arguments to `ListInvoicesAsync` and the receipt reference to `ConfirmCashAsync`; the pinned service signatures still expose the older shapes. The receipt changeset `d447393` contains the expanded signatures and transaction declarations. The pinned merge also contains existing `RecordOnceAsync` replay handling. The compatibility correction should reconcile the omitted pieces with that replay handling, keeping the existing API, validation, and financial behavior. The controller diagnostics are consequences of the service mismatch and do not currently indicate a required controller edit.

Targeted scope required for the next correction: the orphaned configuration declaration and assignment in `Services.cs`, and the invoice filter, cash confirmation and refund compatibility issues in `BillingService.cs`. The current pricing-only scope does not cover either change. Billing and session/configuration owners should review the proposed reconciliation under the applicable local approval workflow.

Generated SQL, all three isolated PostgreSQL migration paths, focused and broader regression, normal parallel and sequential comparison, and the 87 previously excluded integration cases remain pending. No PostgreSQL resources were created or accessed in this checkpoint. No K04 scenario gained runtime evidence, so the historical 60-scenario matrix remains the comparison baseline. The six earlier and two new manual edit paths remain unstaged, and the two reconciled conflict paths still await manual index resolution. The original `Dev-kar` worktree, index, report and both backup refs were preserved. The integration commit checkpoint has not been reached.


---

## Billing and session configuration compatibility checkpoint — 9 December 2026

**Status:** Shared, API and Agent compilation is green in Debug and Release. The full solution, one historical migration path and three focused regression cases still block acceptance. The pinned merge remains open and no manual edits were staged.

Developer authorization covered the session configuration correction in `Services.cs`, the billing compatibility correction in the single new path `BillingService.cs`, and verification. The prior local policy review found no separate mandatory organizational sign-off for this scoped work, and no additional owner sign-offs were asserted. The protected `Dev-kar` and backup refs were preserved. Both integration parents remain `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `8ac892e32aa8c941824bd8633238fc5b90c37087`.

### Pre-correction compilation and attribution

`dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Debug --no-restore` reproduced 33 errors and zero warnings, exit 1, MSBuild 6.27 seconds. Both prior pricing `CS0535` errors were absent. The earlier one-line shared DTO correction was preserved. The issues below were present in the pinned upstream source. `BillingService.cs` and `BillingController.cs` matched that pinned source before the compatibility work. In `Services.cs` the invalid configuration field and assignment matched pinned upstream. The protected local commit and the earlier upstream inspected tip did not contain those partial billing and configuration changes.

| Root | Owner area | Independent cause and correction |
|---|---|---|
| S | Session lifecycle/configuration | `_configuration` was only declared and assigned from a nonexistent constructor argument. Removed those two lines. Existing constructor, tax provider, workflows and DI are unchanged. |
| F | Billing/invoice | The filter query and controller calls existed but the service retained the short signature. Restored the six trailing optional filter parameters in the upstream order. Existing callers, filters, sorting, pagination and controller authorization retain their paths. |
| C | Billing/cash confirmation | The optional reference and normalization were lost during the upstream merge. Restored the existing trim and 100-character bound, passed the value through to the existing cash writer, and retained the existing replay predicates and audit/outbox writes. |
| CT | Billing/transactions | Cash confirmation referenced a missing transaction. Restored the upstream serializable PostgreSQL boundary before reading and updating the invoice. The service commits or rolls back only its own transaction and leaves an existing EF, enlisted or ambient transaction caller-owned. |
| R | Billing/refunds | Refund reason and reference were declared on the public method but not forwarded to the private writer. Restored that forwarding to the existing normalization, audit and refund path. Amount, eligibility and duplicate prevention are unchanged. |
| RT | Billing/transactions | Refund referenced a missing transaction. Restored the same ownership and transaction boundary as cash confirmation. Preserved the existing durable `RecordOnceAsync` replay wrapper and mismatch checks. |

All 33 diagnostics below were emitted by `backend/GamingCafeApi/GamingCafe.Api.csproj`. Controller overload errors and the string-search conversion errors are downstream effects of the omitted signatures.

| File:line:column | Code | Compiler message | Affected member | Root | Diagnostic |
|---|---|---|---|---|---|
| `backend/GamingCafeApi/Services/Services.cs:1586:26` | CS0103 | The name 'configuration' does not exist in the current context | `GamingSessionService` constructor | S | Direct |
| `backend/GamingCafeApi/Controllers/BillingController.cs:29:40` | CS1501 | No overload for method 'ListInvoicesAsync' takes 9 arguments | `List` | F | Cascade |
| `backend/GamingCafeApi/Controllers/BillingController.cs:87:43` | CS1501 | No overload for method 'ConfirmCashAsync' takes 7 arguments | `ConfirmCash` | C | Cascade |
| `backend/GamingCafeApi/Services/BillingService.cs:26:13` | CS0103 | The name 'sessionId' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:27:53` | CS0103 | The name 'sessionId' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:28:13` | CS0103 | The name 'customerId' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:29:83` | CS0103 | The name 'customerId' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:30:40` | CS0103 | The name 'status' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:32:38` | CS0103 | The name 'status' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:40:40` | CS0103 | The name 'search' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:42:24` | CS0103 | The name 'search' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:44:52` | CS1503 | Argument 1: cannot convert from 'int' to 'char' | `ListInvoicesAsync` | F | Cascade |
| `backend/GamingCafeApi/Services/BillingService.cs:46:63` | CS1503 | Argument 1: cannot convert from 'int' to 'char' | `ListInvoicesAsync` | F | Cascade |
| `backend/GamingCafeApi/Services/BillingService.cs:47:100` | CS1503 | Argument 1: cannot convert from 'int' to 'char' | `ListInvoicesAsync` | F | Cascade |
| `backend/GamingCafeApi/Services/BillingService.cs:48:97` | CS1503 | Argument 1: cannot convert from 'int' to 'char' | `ListInvoicesAsync` | F | Cascade |
| `backend/GamingCafeApi/Services/BillingService.cs:50:13` | CS0103 | The name 'fromUtc' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:51:66` | CS0103 | The name 'fromUtc' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:52:13` | CS0103 | The name 'toUtc' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:53:66` | CS0103 | The name 'toUtc' does not exist in the current context | `ListInvoicesAsync` | F | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:189:32` | CS0103 | The name 'boundedRef' does not exist in the current context | `RecordCashAsync` | C | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:212:188` | CS0103 | The name 'boundedRef' does not exist in the current context | `RecordCashAsync` | C | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:228:17` | CS0103 | The name 'tx' does not exist in the current context | `RecordCashAsync` | CT | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:228:35` | CS0103 | The name 'tx' does not exist in the current context | `RecordCashAsync` | CT | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:232:17` | CS0103 | The name 'tx' does not exist in the current context | `RecordCashAsync` | CT | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:232:35` | CS0103 | The name 'tx' does not exist in the current context | `RecordCashAsync` | CT | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:335:53` | CS0103 | The name 'reason' does not exist in the current context | `RecordCashRefundAsync` | R | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:335:70` | CS0103 | The name 'reason' does not exist in the current context | `RecordCashRefundAsync` | R | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:336:48` | CS0103 | The name 'reference' does not exist in the current context | `RecordCashRefundAsync` | R | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:336:75` | CS0103 | The name 'reference' does not exist in the current context | `RecordCashRefundAsync` | R | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:383:17` | CS0103 | The name 'tx' does not exist in the current context | `RecordCashRefundAsync` | RT | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:383:35` | CS0103 | The name 'tx' does not exist in the current context | `RecordCashRefundAsync` | RT | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:387:17` | CS0103 | The name 'tx' does not exist in the current context | `RecordCashRefundAsync` | RT | Direct |
| `backend/GamingCafeApi/Services/BillingService.cs:387:35` | CS0103 | The name 'tx' does not exist in the current context | `RecordCashRefundAsync` | RT | Direct |

### Build matrix

All commands ran from `GCMS-K04-Integration` using `--no-restore`. An intermediate build exposed `CS1061` for the new transaction-enlistment guard. The approved billing file was corrected to reference the EF Core 10 extension through its `System.Transactions` type. The final results below contain neither the original 33 API errors nor this intermediate error.

| Command | Exit | Warnings | Errors | Elapsed seconds |
|---|---:|---:|---:|---:|
| `dotnet build client/GamingCafeClientShared/GamingCafe.Shared.csproj -c Debug --no-restore` | 0 | 0 | 0 | 2.28 |
| `dotnet build client/GamingCafeClientShared/GamingCafe.Shared.csproj -c Release --no-restore` | 0 | 0 | 0 | 1.98 |
| `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Debug --no-restore` | 0 | 0 | 0 | 9.36 |
| `dotnet build backend/GamingCafeApi/GamingCafe.Api.csproj -c Release --no-restore` | 0 | 0 | 0 | 11.38 |
| `dotnet build client/GamingCafeClientAgent/GamingCafe.ClientAgent.csproj -c Debug --no-restore` | 0 | 0 | 0 | 3.53 |
| `dotnet build client/GamingCafeClientAgent/GamingCafe.ClientAgent.csproj -c Release --no-restore` | 0 | 0 | 0 | 2.72 |
| `dotnet build GamingCafe.slnx -c Debug --no-restore` | 1 | 0 | 14 | 22.56 |
| `dotnet build GamingCafe.slnx -c Release --no-restore` | 1 | 0 | 14 | 33.11 |

The four historical Agent `CS0103` errors did not recur. The full solution failures are test compile errors. No projects were disabled or edited outside scope to hide them.

| Project | File:line:column | Code | Compiler message | Root |
|---|---|---|---|---|
| `Tests/BackendTests/GamingCafe.Api.Tests.csproj` | `Tests/BackendTests/SessionPricingAndLifecycleTests.cs:788:15` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/BackendTests/GamingCafe.Api.Tests.csproj` | `Tests/BackendTests/SessionPricingAndLifecycleTests.cs:789:56` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuotedAtUtc' and no accessible extension method 'QuotedAtUtc' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/BackendTests/GamingCafe.Api.Tests.csproj` | `Tests/BackendTests/SessionPricingAndLifecycleTests.cs:790:15` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'TaxPolicy' and no accessible extension method 'TaxPolicy' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/BackendTests/GamingCafe.Api.Tests.csproj` | `Tests/BackendTests/SessionPricingAndLifecycleTests.cs:842:36` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/BackendTests/GamingCafe.Api.Tests.csproj` | `Tests/BackendTests/SessionPricingAndLifecycleTests.cs:866:36` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/BackendTests/GamingCafe.Api.Tests.csproj` | `Tests/BackendTests/SessionPricingAndLifecycleTests.cs:877:36` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/BackendTests/GamingCafe.Api.Tests.csproj` | `Tests/BackendTests/SessionPricingAndLifecycleTests.cs:889:43` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/BackendTests/GamingCafe.Api.Tests.csproj` | `Tests/BackendTests/SessionPricingAndLifecycleTests.cs:900:36` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj` | `Tests/IntegrationTests/DeviceFlowHttpTests.cs:499:108` | CS0103 | The name 'admin' does not exist in the current context | Stale actor variable |
| `Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj` | `Tests/IntegrationTests/SessionManagerHttpTests.cs:278:54` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj` | `Tests/IntegrationTests/SessionManagerHttpTests.cs:279:53` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuotedAtUtc' and no accessible extension method 'QuotedAtUtc' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj` | `Tests/IntegrationTests/SessionManagerHttpTests.cs:291:36` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj` | `Tests/IntegrationTests/SessionManagerHttpTests.cs:305:36` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |
| `Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj` | `Tests/IntegrationTests/SessionManagerHttpTests.cs:320:36` | CS1061 | 'PriceCalculationResultDto' does not contain a definition for 'QuoteReference' and no accessible extension method 'QuoteReference' accepting a first argument of type 'PriceCalculationResultDto' could be found (are you missing a using directive or an assembly reference?) | Signed/persisted quote contract mismatch |

All 13 quote-member diagnostics arise from one contract split. The A03 source commit `316ba20` introduced a signed quote reference flow with `QuoteReference`, `QuotedAtUtc` and `TaxPolicy`. The pinned DTO and service instead expose a persisted `QuoteId`, `CalculatedAtUtc` and quote details, while the pinned A03 tests and frontend still consume the signed reference. Start-session currently binds persisted `QuoteId`. Adding empty DTO fields or renaming assertions would leave runtime behavior inconsistent. Pricing/session and frontend owners must agree on the supported contract before production edits. The device audit fixture references undeclared `admin`, present in both protected and pinned parents. In the tested block `staffUser` is the authenticated denied actor and the audit handler records that actual client identity.

### Migration paths and billing runtime evidence

A fresh, SCRAM-only PostgreSQL 17.11 cluster was created at `127.0.0.1:64780`. Before each run the harness verified server, port, database, owner and cluster data directory. EF used an explicit expected database and the isolated-target guard. SQL came from `dotnet ef migrations script --project backend/GamingCafeApi/GamingCafe.Api.csproj --configuration Release --no-build --output <temporary release.sql>` and the corresponding `--idempotent` invocation. The release SQL SHA-256 was `A3BF11E04A6F1251DE26CD99E096458F8ACA4EAF01659E343A8B3C6433D04667`. The emitted migration transaction order matches all 18 distinct IDs. Historical baselines were reconstructed using only the exact release SQL transactions for IDs present in each pinned Git source tree, then verified against `__EFMigrationsHistory` before calling guarded `dotnet ef database update`. The initial seed required an explicit non-null GST snapshot, so the disposable fixture was corrected before all upgrade attempts.

| Path | Outcome | Evidence |
|---|---|---|
| A — fresh installation | PASS | All 18 release transactions applied. EF subsequently applied zero pending migrations. Pricing, invoice, payment and device objects, event constraint union and all four human revision triggers were checked. |
| B — pinned upstream history | PASS | 17 exact IDs before upgrade. EF applied only `HumanSecurityRevision` for 18 total. Synthetic user, rate, device/session event and invoice survived. |
| C — protected local Phase 4B history | FAIL | Seeded 15 exact IDs plus a `SESSION_TRANSFERRED` event and revision 2. EF ran the pending earlier `PricingSnapshotAndQuotes` migration first. Its replacement event check omits `SESSION_TRANSFERRED` and PostgreSQL rejected it with `23514`. The transaction rolled back, history remained at 15, pricing objects were absent, and synthetic rows and revision 2 survived. The subsequent union migration could not run. |

A restricted effective role had only schema usage, user SELECT and `UPDATE(is_active)` for the security probe. Activation toggling advanced the revision, and transaction rollback preserved the previous status and revision. A supported `HumanSecurityRevision` down/up round trip on path A recovered the exact history and preserved the synthetic rows. No other migration was rolled back. The source migration that drops and recreates the constraint is embedded `Database/Scripts/09_pricing_snapshot_and_quotes.sql`. A Database Owner-approved compatible upgrade is required before deploying from local history. A migration ordered after the failing transaction cannot repair it.

A temporary PostgreSQL billing probe verified invoice filters, sorting/pagination entry point and omitted parameters; two concurrent same-key payments returned the same stored payment and receipt reference; a repeat in a fresh context returned the same identity; a mismatched amount failed; and only one payment, audit and outbox record persisted. Refund restored the net ledger to zero and repeated with the same refund identity. A caller-owned transaction remained current and rolling it back removed the payment, audit and outbox writes and restored invoice status. The final probe exited 0 in 15.95 seconds. It used synthetic rows and the actual application target guard. A separate HTTP probe confirmed anonymous billing returned 401, STAFF cash refund returned 403, authorized invoice listing returned 200, invalid pagination returned 400, and a synthetic financial marker appeared in neither the probed error bodies nor three captured log files. No payment rows were written by the HTTP probe.

### Focused test and transport results

| Suite or probe | Result | Boundary |
|---|---|---|
| Existing `SecurityTests` Debug project | 16 passed, 0 failed, 0 skipped, exit 0, 29.91 seconds wall time | Real Windows certificate and transport checks in the existing suite. |
| Temporary project linking five existing backend test classes | 72 passed, 0 failed, 0 skipped, exit 0, 26.41 seconds wall time | 7 BillingService, 6 BusinessModules, 42 PricingAndTaxRules, 12 middleware logging and 5 HumanAuthorization tests. The normal backend test project remains compile-blocked. |
| Focused linked-source integration, normal parallel settings | 35 passed, 3 failed, 0 skipped, 38 total, exit 1, 103.90 seconds wall time | Compiled the unchanged selected test sources in a temporary project against independent disposable suite/branch databases. |
| Same linked-source integration inventory, sequential diagnostic | 35 passed, 3 failed, 0 skipped, 38 total, exit 1, 135.12 seconds wall time | Same three failures on separate verified suite/branch databases. No global test configuration changed. |
| Development Kestrel smoke | PASS | Loopback liveness/readiness 200, anonymous profile 401, OpenAPI and Scalar 200. |
| Production-configured Kestrel smoke | PASS | Application-scoped CA, PostgreSQL VerifyFull TLS 1.3, Kestrel HTTPS and authenticated SignalR WSS handshake. Liveness/readiness 200, anonymous profile 401, synthetic login and authenticated profile 200, OpenAPI and Scalar 404. |

The temporary integration project linked existing HumanJwtRevocation, PackagedMigration, StationMigration, AdminSessionSnapshot, InMemoryDevModeAuth, SessionOperationIdempotency, K01DeviceLifecycle and BranchFoundationMigration test classes and their stock guard/helper code. This was a focused probe, not the complete integration project. All five human revocation cases, both in-memory cases and the snapshot case passed. Both parameter cases of `ConflictingConcurrentStartsHaveOneWinner` and `RegistrationHeartbeatTimeoutAndRevocationUsePersistedState` passed in both runs. The previous parallel-only primary-key and timeout symptoms were not reproduced in this subset. Full-suite cross-collection behavior is unresolved because the normal integration project fails compilation. The 87 previously excluded Agent-dependent cases were not executed as a complete suite.

The same three focused failures occurred in parallel and sequential runs:

- `PackagedMigrationTests.Upgrade_RefusesAnIncompleteExistingStationStage` correctly refuses the incomplete station phase. Its expected pre-failure history omits `PricingSnapshotAndQuotes`, now correctly present before `StationFoundation`. Update the exact prefix expectation without weakening the schema refusal.
- `PackagedMigrationTests.ExtensionCrossingExpiry_UsesLifecycleServicesAndPreservesPaidLedger` waits for a barrier on `CalculateSessionPriceAsync`, while `ExtendSessionAsync` now calls `CalculateExtensionPriceAsync`. Move the fixture barrier to the actual extension path and preserve the existing timing/ledger assertions.
- `StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign` returned HTTP 500 before its expected conflict. The isolated logs showed PostgreSQL `42703` for `gaming_sessions.customer_type_snapshot`. The legacy fixture has not been prepared with the integrated pricing/session schema. Complete the legacy-to-current fixture schema under test-owner scope while retaining status and station assertions.

The security matrix retains the original 60 scenarios. This checkpoint reconfirmed the scoped evidence for K04-011, K04-013, K04-038 and K04-052–055. K04-060 remains FAIL with the standard test projects compile-blocked and migration path C unresolved. No historical PASS was promoted on the strength of a build or omitted test. The comparison matrix remains 50 PASS, 3 FAIL, 5 BLOCKED and 2 NOT RUN. The current focused checks are not a replacement full matrix or a complete 227-test regression.

### Consolidated remaining scope and protected state

One scope expansion is needed for the quote contract, the device audit fixture, the migration upgrade, and the related fixture corrections. The quote owners must first choose how the route, DTO, service, frontend and tests represent and consume one binding quote. Known affected paths are `client/GamingCafeClientShared/DTOs/SharedDtos.cs`, `backend/GamingCafeApi/Services/Services.cs`, `backend/GamingCafeApi/Controllers/SessionsController.cs`, `Tests/BackendTests/SessionPricingAndLifecycleTests.cs` and `Tests/IntegrationTests/SessionManagerHttpTests.cs`; a persisted-only choice requires scope for the affected frontend consumers and tests. For the isolated device fixture, `Tests/IntegrationTests/DeviceFlowHttpTests.cs` should assert the actual denied `staffUser` actor. For path C, the Database Owner must approve a path that keeps the `SESSION_TRANSFERRED` event valid during the earlier pricing migration, preserving history and records. No historical SQL modification was authorized. The two existing migration fixture paths need scope for the exact ordered prefix, extension barrier and legacy fixture coverage corrections shown above.

All nine manual paths remain unstaged, with manual resolution of the two existing merge index entries still pending. Git's cleanly merged inventory remains 150 staged paths. The original `Dev-kar` HEAD, index and report hashes and both backup refs were verified unchanged. The disposable cluster, test certificates and keys, temporary projects, SQL and raw results were removed after verification. No primary or shared database was accessed. The manual integration commit checkpoint remains pending.


---

## Consolidated quote, fixture and migration scope review

The open integration is still on `integration/Dev-kar-K04-Phase4C-baseline`, with `HEAD` `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `MERGE_HEAD` `8ac892e32aa8c941824bd8633238fc5b90c37087`. The nine existing manual paths and two unresolved index entries were verified. This checkpoint adds investigation evidence only. No source correction, migration change, owner sign-off or new contract approval is recorded.

### Compiler root causes and quote decision

The preceding build matrix and its exact diagnostic table remain the compiler evidence. The 13 `CS1061` diagnostics include ten missing `QuoteReference` references, two missing `QuotedAtUtc` references and one missing `TaxPolicy` reference. `SessionPricingAndLifecycleTests.cs` reports eight at 788:15, 789:56, 790:15, 842:36, 866:36, 877:36, 889:43 and 900:36. `SessionManagerHttpTests.cs` reports five at 278:54, 279:53, 291:36, 305:36 and 320:36. They share one independent contract mismatch. `DeviceFlowHttpTests.cs:499:108` reports the independent `CS0103` for undeclared `admin`. No new normal solution build was attempted.

| Evidence | Existing contract and constraint |
|---|---|
| Protected local `0b97940` | Server-calculated preview and session pricing. Neither the signed reference nor persisted quote ID contract was present in the compared code. |
| A03 source `316ba20` and `A03_SESSION_QUOTE_RATE_SELECTION_ACCEPTANCE_REPORT.md:18–19` | `GET /sessions/calculate-price` returned a signed quote reference, tax policy and a five-minute expiry. Session start verified signature and expiry and compared the signed selection, price and tax with server repricing. This was stateless, with no persisted quote consumption in that implementation. Restart and multi-host verification require compatible signing configuration. Do not restore historical fallback signing material as a production design. |
| Earlier upstream `7267008` and pinned/integrated API | Separate GET preview and POST `/sessions/quotes` binding quote. The server stores a GUID, status, expiry, customer, issuing user and financial snapshots. Session start reads `QuoteId`, checks state, expiry and selection fields, and consumes the tracked row with the session/audit write. The status concurrency token and unique session quote index support a single winner. Extensions use the session snapshot. |
| Pinned/integrated client and test code | Both session UIs call GET preview, require `quoteReference`, and submit it. The request DTO accepts that field, but the integrated service does not inspect it. A reference-only caller reaches server repricing; blank or tampered reference rejection from A03 is absent. The bound quote request has no `RateId`, its issuing call does not forward one, and its consumption checks do not compare an explicit request rate. |

These are conflicting upstream implementation choices and client/test expectations, not evidence that both were intentionally supported. The active controller authorizes ADMIN and SUPER_ADMIN for quote issue and session start. Preview and quote retrieval inherit the controller's STAFF-inclusive scope. The quote stores the customer and issuing user, but has no station binding or issuer ownership match in consumption. Station and device eligibility are checked separately. The start endpoint retains its session idempotency filter, and existing billing replay remains separate from quote consumption. Those boundaries need explicit treatment in any approved contract.

Recommendation for Pricing, Session, Frontend and affected test owners: use the persisted quote as the single binding authority. Preserve computed preview as a preview, carry optional explicit rate through quote creation and compare it on consumption, and update the existing client flows to issue a binding quote and submit its ID. Preserve configured expiry, existing default rate/eligibility, tax/discount/currency/rounding snapshots, customer checks, transaction and concurrency guarantees, same-operation replay and current authorization. Decide whether signed A03 clients must remain compatible before changing the wire contract. If signed compatibility is required, review an explicit verified-reference adapter or approved signed flow, and ensure it cannot bypass the same integrity/consumption rules. Do not add DTO members solely to satisfy the old assertions. Test invalid/stale/mismatched references, duplicate and concurrent starts, restart/multi-host behavior, and full financial reconciliation. No owner decision is recorded.

### Audit and independent fixture reproductions

The audit assertion's `admin.Id` is present in both parents. `SeedUserAsync` persists the STAFF principal and attaches the role. The four denied POST requests authenticate using that `staffUser`, target the same offline device, and must leave its command count unchanged. The result handler normalizes the dispatch route, records `COMMAND_DISPATCH_DENIED` / `DENIED`, and gets actor identity from the authenticated `NameIdentifier` or `sub`. The event Details contain the actor GUID; this denial event does not record a device ID. Keep the target checks on the requests and command rows, and change only the actor assertion to `staffUser.Id`. No production handler change is indicated.

Each existing test ran by itself using `dotnet test <temporary linked GamingCafe.IntegrationTests.csproj> -c Debug --no-build --no-restore --filter FullyQualifiedName~<method>`. The temporary project linked the unchanged packaged/station, base fixture and test guard sources. The normal projects remain compile-blocked. Each run used a fresh branch scratch database on verified SCRAM loopback `127.0.0.1:63500` PostgreSQL 17.11 as `gcms_k04_owner`, with an explicitly verified `gcms_k04_rs_suite` application guard target and independent scratch schemas. The three failures were already observed in both parallel and sequential focused runs.

| Focused method | Independent result | Root and scoped correction |
|---|---|---|
| `PackagedMigrationTests.Upgrade_RefusesAnIncompleteExistingStationStage` | `gcms_branch_stage1_test_rs1`, exit 1, 10.53 seconds. The incomplete-station refusal was reached. Line 492 expected Initial + Branch; actual history also contained Pricing. | Stale fixture expectation after upstream inserted Pricing before Station. Compare the exact Initial, Branch, Pricing prefix and still require the database to reject the incomplete Station stage. |
| `PackagedMigrationTests.ExtensionCrossingExpiry_UsesLifecycleServicesAndPreservesPaidLedger` | `gcms_branch_stage1_test_rs2`, exit 1, 21.26 seconds. Timeout awaiting `entered` at line 163. | The fixture signals `entered` in `CalculateSessionPriceAsync`; production extends via `CalculateExtensionPriceAsync`. Move the fixture gate to that extension calculation and preserve the original deadline, conflict and ledger assertions. |
| `StationMigrationTests.LegacyAndStationStart_UseSameRoute_AndAdminCanReviewAndAssign` | `gcms_branch_stage1_test_rs3`, exit 1, 13.77 seconds. Expected HTTP 409 and got 500 at line 304; isolated log shows `42703` for `g.customer_type_snapshot`. | The legacy SQL fixture is missing schema introduced by the pricing/session migrations. For this route case, prepare the verified isolated schema to match the current model before starting the host. Retain the separate legacy adoption fixtures and all route, actor, conflict, and persistence assertions; check both pricing columns and later session/billing dependencies. |

The disposable cluster stopped, its verified port stopped responding, and the temporary project and database data directory were removed. No primary or shared database was accessed. These reproductions do not replace the prior 38-case suites or change the original 60-scenario matrix.

### Migration strategy for Database Owner decision

The previous runtime paths remain A fresh PASS (18), B pinned-upstream PASS (17 to 18), and C protected-local FAIL (15 remain). C already has `20261206180000_SessionTransferEvent` and `20261209180000_HumanSecurityRevision`. EF starts with the earliest *pending* ID, `20261203120000_PricingSnapshotAndQuotes`, before pending `20261208100000_SessionEventTypesUnion` and `20261208120000_SessionFinalInvoices`. Its resource `Database/Scripts/09_pricing_snapshot_and_quotes.sql:67–74` replaces `session_events_event_type_check` with a list including `DISCOUNT_APPLIED` and omitting `SESSION_TRANSFERRED`. A validated CHECK scans existing rows and rejects a legitimate transfer with SQLSTATE `23514`. The EF wrapper strips the SQL file's outer transaction lines and executes the body transactionally. The verified failure left the 15-entry history, the transfer row and security revision 2 intact, and no partial pricing table. BranchFoundation and Pricing sharing a timestamp prefix does not make them the same ID.

| Option | Exact change surface | A / B / C, history, packaging and risk |
|---|---|---|
| **Recommended if expressly approved: one-literal compatibility amendment** | `Database/Scripts/09_pricing_snapshot_and_quotes.sql` constraint allowed set only, plus regression in `Tests/IntegrationTests/PackagedMigrationTests.cs`. No ID, C# migration class or checked-in release artifact edits proposed. | Include `SESSION_TRANSFERRED` alongside `DISCOUNT_APPLIED` at the failing operation. Fresh installs still reach the later union with all 18 IDs. B already recorded Pricing and skips the amended transaction. C can validate the replacement constraint with original rows in place and then apply the remaining pending IDs. Intended pricing DDL and EF history writes stay atomic. A failed transaction rolls back; Pricing Down remains unsupported and recovery uses a verified backup. The normal generated SQL and bundle inherit the revision, so document the same-ID artifact change and reverify distributions. This requires an explicit historical source exception from the Database Owner. |
| **If historical source is immutable: controlled generated artifact** | Proposed tracked support in `Deployment/Scripts/Build-ProductionRelease.ps1` and `Deployment/Scripts/Apply-Migrations.ps1`, with `Tests/IntegrationTests/PackagedMigrationTests.cs` regression. Do not edit the embedded historical SQL. | A and B keep the normal bundle. C uses a narrowly selected, verified generated SQL artifact which carries the same full Pricing operation with the widened inline predicate. Retain the generated EF history write only after the operation actually executes in the same transaction. No hand-written history row. Verify exact source/target identity and 15-ID history, require stopped writers and backup, and reconcile to the normal bundle only after schema/history verification. A failed operation rolls back; later failure reports its true partial history. Additional packaging and operator complexity warrants Database and release owner review. |
| **Reject sequencing-only, pre-widening-only and later repair** | No file change proposed. | An earlier operation that only widens the current check is overwritten by Pricing. Running the later union first is also overwritten, and a later migration cannot run after the earlier failure. Do not remove or rewrite transfer records, suppress the error, or disable the constraint. |

Test the selected path on independent fresh, pinned-upstream, and local-history databases. Compare event IDs, session and device references, timestamps and attribution, financial/quote snapshots, user/role data and security revisions before and after. Check exact 18-ID inventory and generated SQL for the one-literal option, valid final constraints, ordinary replay, no pending migrations, fault-injected rollback, supported security revision down/up and restricted role behavior. No migration implementation is approved by this checkpoint.

### Consolidated proposed manual change scope

| Exact paths | Owner area / required decision | Minimal correction and effect | Required regression |
|---|---|---|---|
| `backend/GamingCafeApi/Services/Services.cs`, `client/GamingCafeClientShared/DTOs/SharedDtos.cs`; `backend/GamingCafeApi/Controllers/SessionsController.cs` if the approved transition needs routing/status compatibility | Pricing, Session, Shared DTO and API contract owners | Decide authoritative quote and legacy compatibility. For persisted quote adoption, accept/forward optional `rateId` when issuing, match it on consumption, and make any unsupported/conflicting signed reference explicit. Production/API behavior changes, no migration change proposed. | Expiry and inconsistent input, eligible/default/explicit rate, single consume, replay, restart/multi-host, snapshot/extension and financial regression. |
| `frontend/GamingCafeAdmin/src/services/session-billing-api.ts`, `frontend/GamingCafeAdmin/src/types/index.ts`, `frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx`, `frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.tsx`, `frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx`, `frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.test.tsx` | Frontend and affected test owners, after quote decision | For persisted quote adoption, change the two current consumers and test fixtures to issue/select `QuoteId` while preserving rate/tax display and submit guards. Client/API usage changes, no schema change. | Both quote screens, missing/expired/mismatched quote blocking and refresh, request field and snapshots. |
| `Tests/BackendTests/SessionPricingAndLifecycleTests.cs`, `Tests/IntegrationTests/SessionManagerHttpTests.cs` | Backend/session integration test owners and quote owners | Align to the approved binding contract, retaining integrity, mismatch, expiry and financial assertions. Test-only for these files. | All 13 compile locations cleared; signed tamper tests if signed compatibility remains, otherwise persisted identity and consumption integrity with approved expectations. |
| `Tests/IntegrationTests/DeviceFlowHttpTests.cs` | Device/command integration test owner | Use `staffUser.Id` for the four denial audit events. Test-only. | Four 403 responses, correct actor/action/outcome and unchanged target command rows. |
| `Tests/IntegrationTests/PackagedMigrationTests.cs`, `Tests/IntegrationTests/StationMigrationTests.cs` | Integration test, Session and Database owners | Authorize the exact history-prefix and extension-barrier edits, complete only the route fixture's isolated schema, and add a historical transfer upgrade witness. Test-only. | Three individual cases, both 38-case modes, all three upgrade paths. |
| `Database/Scripts/09_pricing_snapshot_and_quotes.sql` or, if the artifact option is chosen, `Deployment/Scripts/Build-ProductionRelease.ps1` and `Deployment/Scripts/Apply-Migrations.ps1` | Database Owner and release owner for packaging | Approve one migration option above. Migration behavior changes without data/type rewrite or public API change. | Three upgrade histories with existing transfers, generated artifacts, transaction failure/rollback and restricted-role probes. |

The original `Dev-kar` worktree remained clean and at the protected commit, and its index/report hashes and both backups were preserved. No source code, migration file, commit, protected ref or staging entry was changed in this investigation. The standard compilation gate, full integrated regression, 87 Agent-dependent cases, and manual commit gate remain pending owner decisions and implementation. No K04 status was promoted.


---

## Consolidated contract decision and release preflight checkpoint

The requester accepted persisted `QuoteId` as the integration's authoritative binding mechanism, preserving signed `QuoteReference` where supported clients require it, and selected historical compatibility Option A subject to explicit Database Owner approval. The STAFF actor and three fixture corrections were accepted as technical objectives. The brief requires applicable targeted owner authorization before implementation. No such sign-off or signed-client deployment decision was supplied or found in the local evidence. This checkpoint is investigation and approval preparation only.

The two current A03 UI flows require a signed reference by source inspection. The A03 acceptance report records signed-flow test results and pending live acceptance, so it does not establish deployment or a coordinated client cutover. Pricing, Session, Frontend and Shared DTO owners must confirm supported clients and choose whether the transition retains verified signed-reference intake or moves all supported clients together to persisted IDs. The authoritative persisted quote still needs approved `rateId` issuance and matching on consumption. If compatibility is retained, preserve tamper/expiry checks and bind both identifiers to the same authoritative quote when both are supplied, with no competing financial authority.

### Deduplicated manual file inventory and applicable owner decisions

The nine existing working-tree paths are preserved. Listed new paths are candidates for the accepted technical objectives, and their targeted authorizations remain pending. The controller is conditional and excluded from the proposed 19-path base scope.

| Repository-relative path | State and purpose | Owner area |
|---|---|---|
| `Tests/IntegrationTests/PackagedMigrationTests.cs` | Existing edit. Pending exact three-ID partial history, extension timing gate and protected-local transfer preservation/rollback coverage. | Integration tests, Session, Database |
| `Tests/IntegrationTests/StationMigrationTests.cs` | Existing edit. Pending current schema provisioning in the isolated legacy route fixture. | Station and integration tests, Database as applicable |
| `Tests/IntegrationTests/AdminSessionSnapshotTests.cs` | Existing fixture correction preserved. | Integration tests, Session |
| `Tests/IntegrationTests/InMemoryDevModeAuthTests.cs` | Existing fixture correction preserved. | Backend Auth and integration tests |
| `Documentation/Verification/Task_1103_K04_Security_Verification.md` | Existing append-only verification evidence. | K04 verification |
| `client/GamingCafeClientShared/DTOs/SharedDtos.cs` | Existing duplicate correction preserved. Pending quote DTO and optional rate reconciliation. | Shared DTO, Pricing, Session |
| `backend/GamingCafeApi/Services/Services.cs` | Existing pricing and configuration corrections preserved. Pending quote issuance, rate binding and signed intake only as approved. | Pricing, Session |
| `Tests/BackendTests/BusinessModulesTests.cs` | Existing test stub correction preserved. | Backend tests |
| `backend/GamingCafeApi/Services/BillingService.cs` | Existing billing compatibility correction preserved. | Billing |
| `frontend/GamingCafeAdmin/src/services/session-billing-api.ts` | Proposed client quote contract, request and validation updates. | Frontend |
| `frontend/GamingCafeAdmin/src/types/index.ts` | Proposed type changes for the approved quote DTO and session-start request. | Frontend, Shared DTO |
| `frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx` | Proposed session page binding through the approved quote flow. | Frontend |
| `frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.tsx` | Proposed Quick Start binding through the approved quote flow. | Frontend |
| `frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx` | Proposed session page contract and error-path assertions. | Frontend test owners |
| `frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.test.tsx` | Proposed Quick Start contract and error-path assertions. | Frontend test owners |
| `Tests/BackendTests/SessionPricingAndLifecycleTests.cs` | Proposed quote integrity, expiry and selected-rate assertions under the approved contract. | Pricing, Session, backend tests |
| `Tests/IntegrationTests/SessionManagerHttpTests.cs` | Proposed HTTP quote/start and payment workflow reconciliation. | Session and integration tests |
| `Tests/IntegrationTests/DeviceFlowHttpTests.cs` | Proposed change at the compiled error to `staffUser.Id`, retaining actor/outcome and target command assertions. | Device/command integration tests |
| `Database/Scripts/09_pricing_snapshot_and_quotes.sql` | Proposed historical-source exception, one accepted event type in the check. | Database Owner, explicit exception pending |
| `backend/GamingCafeApi/Controllers/SessionsController.cs` | Conditional only if the approved signed/persisted transition requires request or response adaptation the existing routes cannot provide. | Session/API contract owner |

### Historical migration and packaging assessment

`09_pricing_snapshot_and_quotes.sql` is embedded by `GamingCafe.Api.csproj` and loaded by `20261203120000_PricingSnapshotAndQuotes`. Release packaging copies SQL scripts, generates offline EF SQL, and creates `GamingCafe.Migrations.exe` from the same source. It records a source manifest and `SHA256SUMS.txt` for release artifacts. Rebuilding an amended same-ID migration would change these artifacts and their hashes. Previously distributed bundles retain their original operation. `ReleasePreflight.ps1` also compares selected embedded SQL bytes with their packaged files; its current resource list omits this pricing script. The EF history evidence tracks migration ID and product version. No per-row SQL checksum enforcement was found. Repository records show this migration applied in prior verification, including the pinned-upstream fixture. There is no verified inventory of deployed sites or which bundle each used.

The rolling constraint on protected-local history is unchanged and remains blocked by SQLSTATE `23514`. If the Database Owner explicitly approves Option A, preserve the migration ID and admit only the existing legitimate transfer event in the failing constraint. Fresh installations would still receive the later union. Upstream databases with Pricing recorded would skip the amended step. Protected-local upgrades would execute the amended transaction, retain existing events, and then reach `SessionEventTypesUnion`. Review regenerated package hashes and retest all three paths. There was no live database connection, historical SQL edit or migration-history edit in this checkpoint.

**Additional packaging blocker reproduced offline.** `dotnet ef migrations script --project backend/GamingCafeApi/GamingCafe.Api.csproj --configuration Release --no-build --output <temporary file>` exited 0 with the fail-closed offline design-time connection. It produced 18 migration IDs and SHA-256 `A3BF11E04A6F1251DE26CD99E096458F8ACA4EAF01659E343A8B3C6433D04667`. Calling `Test-ReleaseMigrationSql` rejected position 3 because it requires `20261203121000_StationFoundation`, while the actual third ID is `20261203120000_PricingSnapshotAndQuotes`. The generated SQL was removed. The full release script was not run; it independently requires the existing unmerged Git entries to be resolved before packaging.

**Separate proposed scope:** `Deployment/Scripts/ReleasePreflight.ps1`, under release and Database owners, is outside the 19-path base proposal. Recognize the actual Pricing migration position, retain per-migration DDL checks, and include pricing SQL in the embedded/package byte comparison. Verify all generated IDs and packaging checks without bypassing the unmerged-index gate. No preflight file was modified.

The original `Dev-kar` worktree and index remained clean and both backup refs were verified. The pinned merge remains open with the same nine manual paths, and no source edits were staged or committed. No compilation or regression outcome or K04 scenario status changed in this review.


## Final consolidated local integration checkpoint — 2026-12-09

### Scope and authorization

The existing merge on `integration/Dev-kar-K04-Phase4C-baseline` has protected first parent `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and pinned second parent `8ac892e32aa8c941824bd8633238fc5b90c37087`. The final brief authorizes the test-only STAFF correction and three test fixture repairs. The final technical scope below has 20 paths. Owner decisions still gate quote compatibility, the historical SQL exception, and release preflight. The previous nine manual paths were preserved. No separate owner sign-off was supplied for the test-only corrections.

| Path | State at this checkpoint |
|---|---|
| `Tests/IntegrationTests/PackagedMigrationTests.cs` | Existing resolution plus approved exact history and extension synchronization fixtures. The protected-local upgrade regression depends on the historical strategy. |
| `Tests/IntegrationTests/StationMigrationTests.cs` | Existing resolution plus test-only current schema for the legacy HTTP route case. |
| `Tests/IntegrationTests/AdminSessionSnapshotTests.cs` | Existing fixture correction. |
| `Tests/IntegrationTests/InMemoryDevModeAuthTests.cs` | Existing fixture correction. |
| `Documentation/Verification/Task_1103_K04_Security_Verification.md` | Append-only evidence. |
| `client/GamingCafeClientShared/DTOs/SharedDtos.cs` | Existing duplicate removal. Quote contract decisions pending. |
| `backend/GamingCafeApi/Services/Services.cs` | Existing pricing/configuration correction. Quote issuance and rate binding pending. |
| `Tests/BackendTests/BusinessModulesTests.cs` | Existing pricing stub correction. |
| `backend/GamingCafeApi/Services/BillingService.cs` | Existing billing correction. |
| `frontend/GamingCafeAdmin/src/services/session-billing-api.ts` | Quote approval pending. |
| `frontend/GamingCafeAdmin/src/types/index.ts` | Quote approval pending. |
| `frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx` | Quote approval pending. |
| `frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.tsx` | Quote approval pending. |
| `frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx` | Quote approval pending. |
| `frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.test.tsx` | Quote approval pending. |
| `Tests/BackendTests/SessionPricingAndLifecycleTests.cs` | Quote approval pending. |
| `Tests/IntegrationTests/SessionManagerHttpTests.cs` | Quote approval pending. |
| `Tests/IntegrationTests/DeviceFlowHttpTests.cs` | Corrected the undefined actor to authenticated `staffUser.Id`. Preserved four 403 responses, command count on the target device, action and outcome. |
| `Database/Scripts/09_pricing_snapshot_and_quotes.sql` | Historical Option A requires explicit Database Owner authorization. |
| `Deployment/Scripts/ReleasePreflight.ps1` | Exact migration inventory and resource parity correction requires Release and Database Owner authorization. |

`backend/GamingCafeApi/Controllers/SessionsController.cs` remains conditional outside this inventory. A documented controller need under the chosen transition and applicable targeted authorization are prerequisites. Both checked-in UIs depend on `QuoteReference` and actual supported/deployed client requirements remain unverified. Pricing, Session, Frontend and Shared DTO owners must confirm either a coordinated persisted-`QuoteId` cutover or verified signed-reference intake bound to the same persisted quote. The technical decision fixes persisted `QuoteId` as authoritative, with the selected `rateId` bound at issuance and consumption. No owner decision on client compatibility was recorded.

### Test-only changes

- The packaged upgrade fixture asserts the exact history prefix `20261202120000_InitialPostgreSqlSchema`, `20261203120000_BranchFoundation`, `20261203120000_PricingSnapshotAndQuotes` while retaining incomplete Station rejection.
- The extension/expiry fixture now synchronizes `CalculateExtensionPriceAsync` after the inner calculation and before returning. The existing timing control, conflict, ledger and transaction assertions remain.
- The station route fixture layers the compiled pricing and later migrations into its own legacy scratch schema using Npgsql-generated DDL and existing SQL operations. Other station migration cases retain their legacy provisioning. The route assertions include the original 409, successful legacy and station starts, and administrative access checks.

### Offline release SQL and preflight verification

`dotnet ef migrations script --project backend/GamingCafeApi/GamingCafe.Api.csproj --configuration Release --no-build --output <temp>/integrated-release.sql` exited 0, using a design-time-only `build-metadata.invalid` connection. SHA-256 `A3BF11E04A6F1251DE26CD99E096458F8ACA4EAF01659E343A8B3C6433D04667`. The generated artifact wrote 18 distinct full IDs into `"__EFMigrationsHistory"` in the sequence below. Protected `git ls-tree` has 15 migrations and omits PricingSnapshotAndQuotes, SessionEventTypesUnion and SessionFinalInvoices. Pinned upstream has 17 and omits HumanSecurityRevision.

```text
20261202120000_InitialPostgreSqlSchema
20261203120000_BranchFoundation
20261203120000_PricingSnapshotAndQuotes
20261203121000_StationFoundation
20261203122000_EnrollmentRevision
20261203170000_K01LayoutsAndTelemetry
20261203202951_BusinessModulesAndArenaActions
20261204190000_CommandLifecycle
20261204200000_CommandObservation
20261206160000_SessionRevision
20261206170000_DeviceSessionRevision
20261206180000_SessionTransferEvent
20261207120000_SessionOperationIdempotency
20261207130000_DurableSessionCompletionLock
20261207140000_SessionInvoiceFinalization
20261208100000_SessionEventTypesUnion
20261208120000_SessionFinalInvoices
20261209180000_HumanSecurityRevision
```

`ReleasePreflight.ps1:136` extracts history IDs from INSERT statements but requires only a prefix of Initial, Branch, Station and Enrollment. It checks DDL within the first four blocks and returns all extracted IDs without validating the tail. The real integrated SQL failed at position three. A disposable probe loaded only the function definition via PowerShell AST and called `Test-ReleaseMigrationSql -SqlPath <temp artifact>`. The exit column below is the probe classification of that validator call, with 1 for a throw. The driver shell itself exited 0. No SQL was executed during these offline probes.

| Artifact | Validator exit | SHA-256 |
|---|---:|---|
| Real integrated artifact | 1, expected Station at position 3 | `A3BF11E04A6F1251DE26CD99E096458F8ACA4EAF01659E343A8B3C6433D04667` |
| Legacy prefix only, tail missing | 0 | `CF6B63C403E725BBCF3F3320B0196E58028AE0116129D416245DDD2672A423C2` |
| Duplicate ID after prefix | 0 | `0D53BE489718D03608B1CEAC441222DDE878D633BC0F3C63BC418FBB0BAFBE75` |
| Unexpected ID after prefix | 0 | `108D661B1D550DD13C68605B1879008DB358481B5563F77C66F03BA74E959CDF` |
| Incorrect order after prefix | 0 | `0C500B0EF59ECBBF25253E15B4EC771D1A9E0B3AA04CA5BAA3C7A4551B8B7EB5` |
| Swapped required prefix IDs | 1, order | `08D4E6CA04E9591369312DE36AEF462A2D8BF4CA7BD4757EA41DCAE8AD349C9E` |
| Missing required prefix DDL | 1, missing branch-table DDL | `75DD4C00CA831ECB1CA31DD8B89D6C2CA28A8C604D0B02D579412FF9D99AF015` |

The exact proposed repair is to validate the complete ordered inventory above against complete IDs extracted from history inserts, reject missing, duplicate, unexpected and out-of-order entries, retain and anchor DDL checks to the matching migration block, and add `09_pricing_snapshot_and_quotes.sql` to packaged/embedded SHA-256 parity verification in `Assert-ReleaseMigrationResources`. Preserve all existing packaging, safety, integrity and configuration gates. Full packaging still requires resolving the existing unmerged index entries at the manual checkpoint. The current validator source was left intact pending authorization.

### Historical PostgreSQL upgrade

The previous three-path evidence stands. Fresh installed 18 and pinned upstream 17 upgraded to 18. Protected local 15 was blocked by `23514`: its legitimate `SESSION_TRANSFERRED` row was rejected when pending PricingSnapshotAndQuotes recreated the event CHECK before SessionEventTypesUnion. Rollback preserved the original row and security revision. Approved-in-principle Option A adds only `'SESSION_TRANSFERRED'` to the existing whitelist. The migration ID and history rows are preserved. Explicit Database Owner authorization is pending and the post-correction three-path acceptance run remains pending.

### Compilation and regression

| Verification | Result |
|---|---|
| Shared, API and Agent, Debug and Release | All six `dotnet build <project> -c <configuration> --no-restore --nologo -v:q` runs exited 0, each with zero warnings and errors. |
| Full solution, Debug and Release | Both `dotnet build GamingCafe.slnx -c <configuration> --no-restore --nologo -v:q` runs exited 1 with 13 unique `CS1061` errors. Eight are in `SessionPricingAndLifecycleTests.cs` and five in `SessionManagerHttpTests.cs`, covering `QuoteReference`, `QuotedAtUtc` and `TaxPolicy`. The STAFF `CS0103`, 33 previous API compiler errors, duplicate DTO, interface and historical Agent compiler errors did not recur. |
| Standalone solution security project | `dotnet test Tests/SecurityTests/GamingCafe.SecurityTests.csproj -c Release --no-restore --no-build --nologo` exited 0, 16 passed. |
| Admin and Operations frontend | On a disposable source copy, `npm ci --offline --no-audit --no-fund --ignore-scripts`, `tsc --noEmit`, `npm run build` and `npm test` each exited 0. Both build entry points emitted. Vitest passed 225 tests across 23 files. The bundle emitted a third-party Rollup annotation warning and a chunk-size warning. This verifies the checked-in client behavior. The pending quote transition still requires its own verification. |
| Focused PostgreSQL inventory, default parallel | 38 passed, 0 failed or skipped, exit 0. |
| Focused PostgreSQL inventory, sequential diagnostics | 38 passed, 0 failed or skipped, exit 0. |
| Previously excluded Agent classes, default parallel | 87 discovered, 69 passed, 18 failed, 0 skipped, exit 1. |
| Previously excluded Agent classes, sequential diagnostics | 87 discovered, 65 passed, 22 failed, 0 skipped, exit 1. |
| Normal full backend and integration projects | Execution blocked at their quote-contract compiler errors. Existing billing, receipt, refund and Production evidence remains in earlier checkpoints. Full integrated quote, financial, security and cross-collection acceptance is pending. |

The two linked test projects reused checked-in source and fixture inputs in disposable directories. The 38-case inventory linked the same eight classes as the preceding focused checkpoint. The 87-case run compiled and discovered every case in `DeviceFlowHttpTests.cs`, `IntegrationWorkflowTests.cs`, `ObservedLockRecoveryTests.cs` and `PostgreSqlIntegrationTests.cs`, with the normal Agent reference. No replacement tests were added to the repository. The parallel run used normal xUnit collection defaults. The sequential run passed `-- xUnit.ParallelizeTestCollections=false` only on its test invocation. The two modes were given independent databases. Counts for repeated cases are reported per run.

In the first focused correction rerun, both packaged cases passed and the station route returned 401 because role assignment advances the real persisted security revision. The final route fixture reads the persisted admin and STAFF rows before signing test tokens. Both final runs passed the three repaired cases, including the legacy HTTP 409, preserved successful routes and the paid-ledger race. Both idempotency cases and the K01 heartbeat case passed in each final focused run. The historic parallel-only `system_settings_pkey` and 40-second heartbeat timeout were absent from this focused inventory. The settings repository still reads before insert, and some integration fixtures share the tax settings keys. The four-class Agent subset includes a fixture writing `heartbeat_timeout_seconds` but does not include the historic K01 heartbeat test. Reproducing the interaction needs the normal full integration assembly. No settings or timeout behavior was edited.

The updated STAFF case `Dispatch_OfflineDevice_Behaviour_AndBulkAuthorization` passed within both Agent runs. It exercised the four denied routes and the unchanged target-device command count. An earlier single-case filter used the wrong method substring and matched zero tests. The reported evidence is from the two 87-case runs. The Agent failures include command receipt 404s, deadline status and timeout differences, command lifecycle states, Windows journal sharing violations, journal byte comparisons, and four PostgreSQL audit-user foreign-key errors (`23503`). These are separately tracked regressions whose fixes need failure-specific review and authorization for any additional source paths.

Disposable database target checks verified PostgreSQL 17.11, SCRAM on 127.0.0.1, role `gcms_k04_owner`, expected database names and a data directory created for the run. The final focused targets used port 61170 with database suffix `8eda7314f081`. The Agent sample used port 49832 with suffix `44542a95f6bc`. Each mode used `gcms_k04_<mode>_<suffix>` and a separate `gcms_branch_stage1_test_<mode>_<suffix>`. Tests used synthetic users and simulated Agents. The scratch servers stopped, `pg_isready` returned 2 (no response) and their verified data directories were removed. Earlier focused attempts on ports 62075 and 49770 were stopped and cleaned in the same way.

The original 60-scenario K04 matrix retains its scenario-level counts (50 passed, 3 failed, 5 blocked and 2 not run). The five human JWT revocation focused cases passed in both modes. The focused, standalone security and Agent samples were kept separate from that scenario tally.

### Agent cases with a failure in either run

| Test case | Parallel | Sequential |
|---|---|---|
| `DeviceFlowHttpTests.AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "FAILED", error: "Agent execution failed")` | Failed | Failed |
| `DeviceFlowHttpTests.AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "SUCCEEDED", error: null)` | Failed | Failed |
| `DeviceFlowHttpTests.CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: False)` | Failed | Failed |
| `DeviceFlowHttpTests.CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: True)` | Failed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "GET_STATUS", scenario: 3)` | Failed | Passed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 0)` | Failed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 1)` | Failed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 2)` | Passed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "LOCK", scenario: 0)` | Passed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "LOCK", scenario: 1)` | Failed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "RESTART", scenario: 0)` | Passed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "RESTART", scenario: 1)` | Passed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SHUTDOWN", scenario: 0)` | Passed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SHUTDOWN", scenario: 1)` | Failed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SLEEP", scenario: 0)` | Passed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SLEEP", scenario: 1)` | Failed | Failed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "UNLOCK", scenario: 0)` | Failed | Passed |
| `DeviceFlowHttpTests.Task25_FailingCommandEndToEndAcceptance_AgentExecutorJournalToPostgresAndDistinctTerminalStatuses` | Failed | Failed |
| `DeviceFlowHttpTests.Tasks11To20_EnforcesRoleMatrixErrorsPowerSessionIsolationAndK03R01Lifecycle` | Failed | Failed |
| `ObservedLockRecoveryTests.RetryExhaustion_MaintenancePreservation_AndRealAgentWorkerRecoveryWorkEndToEnd` | Failed | Failed |
| `PostgreSqlIntegrationTests.ConcurrentPauseAndTermination_UseLifecycleServicesAndPreserveLedger` | Failed | Failed |
| `PostgreSqlIntegrationTests.PostgreSql_PausedSession_RealIpcRestart_BackendOutage_And_InterruptedOrdering_PreserveBilling` | Failed | Failed |
| `PostgreSqlIntegrationTests.RealSignalR_AgentReconcilesStaleEventsAndReplayedOrderingWithCurrentSession` | Failed | Failed |
| `PostgreSqlIntegrationTests.RealSignalR_ExtensionVersusExpiry_And_LostLifecycleNotifications_ReconcileSafely` | Failed | Failed |

All other 63 discovered Agent-dependent cases passed in both modes. Of the 24 cases above, 16 failed in both modes.

The frontend copy and the six harness directories were removed. Thirteen Agent fixture scratch directories left by Windows journal sharing failures contained only their synthetic journals and locks. They were identified by fixture-created names, creation time within the two TRX execution intervals, and known contents, then removed after the test hosts exited.

### Manual review checkpoint

The merge remains open with 150 automatically staged upstream paths and two unmerged index entries. These are the exact ten current manual paths. This staging draft applies to the present worktree and is deferred until the pending owner decisions, expanded regression findings and revised integration inventory have been reviewed.

```powershell
$integration = 'C:/Users/Personal/Desktop/project/gaming/GCMS-K04-Integration'
$manual = @(
    'Tests/IntegrationTests/PackagedMigrationTests.cs'
    'Tests/IntegrationTests/StationMigrationTests.cs'
    'Tests/IntegrationTests/AdminSessionSnapshotTests.cs'
    'Tests/IntegrationTests/InMemoryDevModeAuthTests.cs'
    'Documentation/Verification/Task_1103_K04_Security_Verification.md'
    'client/GamingCafeClientShared/DTOs/SharedDtos.cs'
    'backend/GamingCafeApi/Services/Services.cs'
    'Tests/BackendTests/BusinessModulesTests.cs'
    'backend/GamingCafeApi/Services/BillingService.cs'
    'Tests/IntegrationTests/DeviceFlowHttpTests.cs'
)
git -C $integration add -- @manual
git -C $integration diff --name-only --diff-filter=U
git -C $integration status
```

After the gates pass, the proposed manual commit message is `merge: integrate Development/review while preserving K04 security remediation`. The remaining blockers are the quote compatibility and rate contract decision, explicit Database Owner approval of the protected-local history fix, Release and Database Owner approval of the preflight correction, and review of the Agent failures for any required scope expansion. Complete backend, integration, post-correction three-path migration and packaging verification are pending.


The original Dev-kar was verified clean at the protected SHA. Its index and report SHA-256 matched the opening fingerprints. Both immutable backup references also matched their opening SHAs.

Backup refs at close: backup/Dev-kar-K04-Phase4B-20261209 = 0b97940aff7ffa0e8b506b01db9c579d23e4e517, backup/Dev-kar-before-merge = 9066f3cee59feba29bf5ee0de2d14b1a8f65e9ec.

Manual-path porcelain status (the two UU entries still require manual staging).

```text
 M Documentation/Verification/Task_1103_K04_Security_Verification.md
MM Tests/BackendTests/BusinessModulesTests.cs
MM Tests/IntegrationTests/AdminSessionSnapshotTests.cs
MM Tests/IntegrationTests/DeviceFlowHttpTests.cs
AM Tests/IntegrationTests/InMemoryDevModeAuthTests.cs
UU Tests/IntegrationTests/PackagedMigrationTests.cs
UU Tests/IntegrationTests/StationMigrationTests.cs
MM backend/GamingCafeApi/Services/BillingService.cs
MM backend/GamingCafeApi/Services/Services.cs
MM client/GamingCafeClientShared/DTOs/SharedDtos.cs
```

Exact automatically staged upstream inventory from git diff --cached --name-status --diff-filter=ACDMRT.

```text
A	A03_PAYMENT_RECEIPT_RECONCILIATION_ACCEPTANCE_REPORT.md
A	A03_SESSION_QUOTE_RATE_SELECTION_ACCEPTANCE_REPORT.md
A	Database/Scripts/09_pricing_snapshot_and_quotes.sql
A	Database/Scripts/10_baseline_ef_migration_history.sql
M	Deployment/Scripts/Backup-Database.ps1
M	Deployment/Scripts/Build-ProductionRelease.ps1
A	Deployment/Scripts/Grant-ApplicationRole.ps1
M	Deployment/Scripts/Restore-Database.ps1
A	Documentation/Audit/DEV-MAN/DEV-MAN-01_Architecture_Review.md
A	Documentation/Audit/DEV-MAN/DEV-MAN-02_Integration_Verification.md
A	Documentation/Audit/DEV-MAN/DEV-MAN-03_Requirement_Gap_Analysis.md
A	Documentation/Audit/DEV-MAN/DEV-MAN-04_Integration_Dependencies.md
A	Documentation/Audit/DEV-MAN/GCMS_Build_Release_Checklist.md
A	Documentation/Audit/DEV-MAN/GCMS_Overall_Audit_Summary.md
A	Documentation/Audit/DEV-MAN/evidence/01_database_setup.txt
A	Documentation/Audit/DEV-MAN/evidence/02_dotnet_test_postgresql.txt
A	Documentation/Audit/DEV-MAN/evidence/03_api_probes_postgresql.txt
A	Documentation/Audit/DEV-MAN/evidence/04_inmemory_signin.txt
A	Documentation/Audit/DEV-MAN/evidence/05_frontend_install_audit_build.txt
A	Documentation/Audit/DEV-MAN/evidence/06_release_packaging.txt
A	Documentation/Audit/DEV-MAN/evidence/07_clean_head_build_test.txt
A	Documentation/Audit/DEV-MAN/evidence/08_nuget_vulnerable_packages.txt
A	Documentation/Audit/DEV-MAN/evidence/rev2/01_all_tests_integration.txt
A	Documentation/Audit/DEV-MAN/evidence/rev2/02_release_build.txt
A	Documentation/Audit/DEV-MAN/evidence/rev2/03_db_scripts_01_09.txt
A	Documentation/Audit/DEV-MAN/evidence/rev2/04_ef_migrations.txt
A	Documentation/Audit/DEV-MAN/evidence/rev2/05_nuget_vulnerable.txt
A	Documentation/Audit/DEV-MAN/evidence/rev2/06_frontend_tests_audit.txt
A	Documentation/Audit/DEV-MAN/evidence/rev2/07_live_api_verification.txt
A	Documentation/Audit/DEV-MAN/evidence/rev2/08_release_packaging.txt
M	Documentation/ClientAgent.md
A	Documentation/Production/BackupAndRecoveryRunbook.md
M	Documentation/Production/LANDeploymentGuide.md
M	Documentation/Security.md
M	Documentation/Troubleshooting.md
A	Documentation/Verification/M02_Feature_Walkthrough_Report.html
A	Documentation/Verification/M02_Feature_Walkthrough_Report.pdf
A	Documentation/Verification/M02_Final_Invoice_Report.md
A	Documentation/Verification/M02_screenshots/01_active_session.jpg
A	Documentation/Verification/M02_screenshots/02_end_session_confirm.jpg
A	Documentation/Verification/M02_screenshots/03_session_completed.jpg
A	Documentation/Verification/M02_screenshots/04_source_invoices.jpg
A	Documentation/Verification/M02_screenshots/05_get_final_invoice.jpg
A	Documentation/Verification/M02_screenshots/06_repeated_requests.jpg
A	Documentation/Verification/M02_screenshots/07_db_final_invoice.jpg
A	Documentation/Verification/M02_screenshots/08_invalid_sessions.jpg
A	Documentation/Verification/M02_screenshots/09_concurrent_requests.jpg
A	Documentation/Verification/M02_screenshots/10_immutability.jpg
A	Documentation/Verification/M02_screenshots/11_db_checks.jpg
A	Documentation/Verification/M02_screenshots/raw/01_source_invoices.txt
A	Documentation/Verification/M02_screenshots/raw/02_get_final_invoice.txt
A	Documentation/Verification/M02_screenshots/raw/03_post_repeat.txt
A	Documentation/Verification/M02_screenshots/raw/04_db_final_invoice.txt
A	Documentation/Verification/M02_screenshots/raw/05_invalid_sessions.txt
A	Documentation/Verification/M02_screenshots/raw/06_concurrent.txt
A	Documentation/Verification/M02_screenshots/raw/07_immutability.txt
A	Documentation/Verification/M02_screenshots/raw/08_db_checks.txt
A	GCMS_TASKS_1_TO_20_COMPLETION_AUDIT.md
M	Readme.md
A	TASKS_11_TO_15_BILLING_INTEGRATION_REPORT.md
A	TASKS_16_TO_20_ACCEPTANCE_REPORT.md
M	Tests/BackendTests/BillingServiceTests.cs
M	Tests/BackendTests/BusinessModulesTests.cs
A	Tests/BackendTests/FinalInvoiceComposerTests.cs
A	Tests/BackendTests/PricingAndTaxRulesTests.cs
M	Tests/BackendTests/SessionPricingAndLifecycleTests.cs
A	Tests/BackendTests/WakeOnLanTests.cs
A	Tests/ClientTests/AgentServiceBlockerTests.cs
M	Tests/IntegrationTests/AdminSessionSnapshotTests.cs
A	Tests/IntegrationTests/AgentBackendContractE2ETests.cs
M	Tests/IntegrationTests/DeviceFlowHttpTests.cs
A	Tests/IntegrationTests/InMemoryDevModeAuthTests.cs
A	Tests/IntegrationTests/M02FinalInvoiceTests.cs
A	Tests/IntegrationTests/M03/M03ConcurrencyTests.cs
A	Tests/IntegrationTests/M03/M03SchemaAndIntegrityTests.cs
A	Tests/IntegrationTests/M03/M03TestInfrastructure.cs
A	Tests/IntegrationTests/M03/M03TransactionRollbackTests.cs
M	Tests/IntegrationTests/ObservedLockRecoveryTests.cs
M	Tests/IntegrationTests/PostgreSqlIntegrationTests.cs
A	Tests/IntegrationTests/PricingPostgreSqlIntegrationTests.cs
M	Tests/IntegrationTests/SessionCompletionLockTests.cs
M	Tests/IntegrationTests/SessionManagerHttpTests.cs
M	Tests/IntegrationTests/SessionOperationIdempotencyTests.cs
M	Tests/IntegrationTests/TenAgentConcurrencyTests.cs
A	Tools/Database/Invoke-IsolatedBackupRestoreDrill.ps1
A	Tools/Dev/Start-GcmsDevStack.ps1
A	Tools/GamingCafe.DeviceSimulator/DemoData.cs
M	Tools/GamingCafe.DeviceSimulator/Program.cs
M	backend/GamingCafeApi/Controllers/BillingController.cs
M	backend/GamingCafeApi/Controllers/BusinessModulesController.cs
M	backend/GamingCafeApi/Controllers/DeviceControllers.cs
A	backend/GamingCafeApi/Controllers/FinalInvoicesController.cs
A	backend/GamingCafeApi/Controllers/PricingAdminController.cs
M	backend/GamingCafeApi/Controllers/SessionsController.cs
M	backend/GamingCafeApi/Data/DatabaseSchemaCompatibility.cs
M	backend/GamingCafeApi/Data/GamingCafeDbContext.cs
M	backend/GamingCafeApi/Data/GamingCafeDbContextFactory.cs
A	backend/GamingCafeApi/Data/InMemoryDevSeeder.cs
A	backend/GamingCafeApi/Data/Migrations/20261203120000_PricingSnapshotAndQuotes.cs
A	backend/GamingCafeApi/Data/Migrations/20261208100000_SessionEventTypesUnion.cs
A	backend/GamingCafeApi/Data/Migrations/20261208120000_SessionFinalInvoices.cs
M	backend/GamingCafeApi/GamingCafe.Api.csproj
M	backend/GamingCafeApi/Interfaces/IRepositories.cs
M	backend/GamingCafeApi/Models/Entities.cs
A	backend/GamingCafeApi/Models/SessionFinalInvoice.cs
M	backend/GamingCafeApi/Program.cs
M	backend/GamingCafeApi/Repositories/Repositories.cs
M	backend/GamingCafeApi/Services/BillingService.cs
A	backend/GamingCafeApi/Services/FinalInvoiceComposer.cs
M	backend/GamingCafeApi/Services/FinanceAndOperationsServices.cs
A	backend/GamingCafeApi/Services/InvoiceFinalizationService.cs
A	backend/GamingCafeApi/Services/PricingAdminService.cs
A	backend/GamingCafeApi/Services/PricingConfiguration.cs
M	backend/GamingCafeApi/Services/Services.cs
A	backend/GamingCafeApi/Services/WakeOnLanSender.cs
A	backend/GamingCafeApi/migration_upgrade.sql
M	client/GamingCafeClientAgent/Agent/AgentWorkerService.cs
M	client/GamingCafeClientAgent/Program.cs
M	client/GamingCafeClientAgent/Security/DeviceIdentity.cs
M	client/GamingCafeClientShared/DTOs/SharedDtos.cs
M	frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx
M	frontend/GamingCafeAdmin/AdminDashboard/src/features/__tests__/BusinessModules.test.tsx
D	frontend/GamingCafeAdmin/AdminDashboard/src/features/billing/pages/Billing.tsx
M	frontend/GamingCafeAdmin/AdminDashboard/src/features/device-operations.tsx
M	frontend/GamingCafeAdmin/AdminDashboard/src/features/floor/pages/Floor.tsx
D	frontend/GamingCafeAdmin/AdminDashboard/src/features/members/pages/Members.tsx
D	frontend/GamingCafeAdmin/AdminDashboard/src/features/notifications/pages/Notifications.tsx
M	frontend/GamingCafeAdmin/AdminDashboard/src/features/operations/CashDrawer.tsx
M	frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.test.tsx
M	frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.tsx
D	frontend/GamingCafeAdmin/AdminDashboard/src/features/settings/pages/SettingsPage.tsx
D	frontend/GamingCafeAdmin/AdminDashboard/src/features/staff/pages/StaffPage.tsx
M	frontend/GamingCafeAdmin/AdminDashboard/src/services/device-operations.test.ts
M	frontend/GamingCafeAdmin/AdminDashboard/src/services/live.ts
M	frontend/GamingCafeAdmin/AdminDashboard/src/services/modulesApi.ts
M	frontend/GamingCafeAdmin/shared-ui/src/ReceiptDialog.tsx
M	frontend/GamingCafeAdmin/src/pages/AuditLogsPage.tsx
M	frontend/GamingCafeAdmin/src/pages/BillingPage.tsx
M	frontend/GamingCafeAdmin/src/pages/DevicesPage.tsx
M	frontend/GamingCafeAdmin/src/pages/RolesPage.tsx
M	frontend/GamingCafeAdmin/src/pages/SecurityEventsPage.tsx
M	frontend/GamingCafeAdmin/src/pages/SecurityPoliciesPage.tsx
M	frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx
M	frontend/GamingCafeAdmin/src/pages/SettingsPage.tsx
M	frontend/GamingCafeAdmin/src/pages/UsersPage.tsx
M	frontend/GamingCafeAdmin/src/pages/__tests__/BillingAndSessions.test.tsx
A	frontend/GamingCafeAdmin/src/pages/__tests__/SettingsTax.test.tsx
A	frontend/GamingCafeAdmin/src/services/session-billing-api.ts
M	frontend/GamingCafeAdmin/src/types/index.ts
A	migration_upgrade.sql
```

## Agent regression investigation and remaining integration gate — 2026-12-09

### Integration and evidence

The integration branch `integration/Dev-kar-K04-Phase4C-baseline` still has `HEAD=0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `MERGE_HEAD=8ac892e32aa8c941824bd8633238fc5b90c37087`. The preceding checkpoint's 20-path proposal still applies. `backend/GamingCafeApi/Controllers/SessionsController.cs` remains conditional. The completed Debug/Release component builds, 16 standalone security cases, both focused 38-case PostgreSQL runs, 225 frontend cases and 18-migration EF SQL generation are carried forward from that checkpoint.

The complete original mode TRX files were unavailable. The retained checkpoint supplied the original 24 failure identities and outcomes, and the retained follow-up `discovered.log` supplied all 87 exact discovered identities. Every recorded failing identity matched an exact discovery identity. The other 63 cases passed in both modes according to the checkpoint. Per-case diagnostics below come from retained targeted TRX and the fresh reproduction, with the original diagnostic gap marked explicitly for the intermittent cases. The original parallel and sequential counts refer to the same 87 tests.

| Original comparison | Count |
|---|---:|
| Parallel passed / failed | 69 / 18 (79.31% passed) |
| Sequential passed / failed | 65 / 22 (74.71% passed) |
| Unique failures | 24 |
| Failed both modes | 16 |
| Failed only in parallel | 2 |
| Failed only sequentially | 6 |
| Passed both modes | 63 |

### Unique failure comparison

The category table supplies expected behavior, root-cause evidence, owner and next investigation for each matrix row. Source paths in that table are under `backend/GamingCafeApi`, `client/GamingCafeClientAgent` or `Tests/IntegrationTests` as indicated.

| Test class | Exact method and parameters | Parallel | Sequential | Category | Actual result and assertion or exception from the independent run |
|---|---|---|---|---|---|
| DeviceFlowHttpTests | `AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "FAILED", error: "Agent execution failed")` | Failed | Failed | Receipt | `HttpRequestException`, HTTP 404 on the duplicate receipt. `DeviceFlowHttpTests.cs:601, DeviceFlowHttpTests.cs:627`. |
| DeviceFlowHttpTests | `AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "SUCCEEDED", error: null)` | Failed | Failed | Receipt | `HttpRequestException`, HTTP 404 on the duplicate receipt. `DeviceFlowHttpTests.cs:601, DeviceFlowHttpTests.cs:627`. |
| DeviceFlowHttpTests | `CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: False)` | Failed | Failed | Deadline | Expected HTTP 404, received 200. `DeviceFlowHttpTests.cs:657`. |
| DeviceFlowHttpTests | `CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: True)` | Failed | Failed | Deadline | `TaskCanceledException` after polling for `EXPIRED`. `DeviceFlowHttpTests.cs:665`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "GET_STATUS", scenario: 3)` | Failed | Passed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 0)` | Failed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 1)` | Failed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 2)` | Passed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "LOCK", scenario: 0)` | Passed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "LOCK", scenario: 1)` | Failed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "RESTART", scenario: 0)` | Passed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "RESTART", scenario: 1)` | Passed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SHUTDOWN", scenario: 0)` | Passed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SHUTDOWN", scenario: 1)` | Failed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SLEEP", scenario: 0)` | Passed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SLEEP", scenario: 1)` | Failed | Failed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "UNLOCK", scenario: 0)` | Failed | Passed | Connected | Passed in the targeted run. Original per-row diagnostic unavailable. Fixture at `DeviceFlowHttpTests.cs:760–870`. |
| DeviceFlowHttpTests | `Task25_FailingCommandEndToEndAcceptance_AgentExecutorJournalToPostgresAndDistinctTerminalStatuses` | Failed | Failed | Task25 | `IOException` deleting `command-journal.bin.lock`. A server warning also recorded receipt rejection. `DeviceFlowHttpTests.cs:1220`. |
| DeviceFlowHttpTests | `Tasks11To20_EnforcesRoleMatrixErrorsPowerSessionIsolationAndK03R01Lifecycle` | Failed | Failed | Role matrix | Expected `ACKNOWLEDGED`, found `DISPATCHED`. `DeviceFlowHttpTests.cs:1056, DeviceFlowHttpTests.cs:1077`. |
| ObservedLockRecoveryTests | `RetryExhaustion_MaintenancePreservation_AndRealAgentWorkerRecoveryWorkEndToEnd` | Failed | Failed | Recovery | Expected `SUCCEEDED`, found `DISPATCHED`. Journal marked delivered. `ObservedLockRecoveryTests.cs:564, ObservedLockRecoveryTests.cs:573`. |
| PostgreSqlIntegrationTests | `ConcurrentPauseAndTermination_UseLifecycleServicesAndPreserveLedger` | Failed | Failed | Audit race | `DbUpdateException` / `23503 audit_logs_user_id_fkey`. Actor control passed. `PostgreSqlIntegrationTests.cs:691`. |
| PostgreSqlIntegrationTests | `PostgreSql_PausedSession_RealIpcRestart_BackendOutage_And_InterruptedOrdering_PreserveBilling` | Failed | Failed | Audit IPC | `DbUpdateException` / `23503 audit_logs_user_id_fkey`. Actor control passed. `PostgreSqlIntegrationTests.cs:1220`. |
| PostgreSqlIntegrationTests | `RealSignalR_AgentReconcilesStaleEventsAndReplayedOrderingWithCurrentSession` | Failed | Failed | Audit ordering | `DbUpdateException` / `23503 audit_logs_user_id_fkey`. Actor control passed. `PostgreSqlIntegrationTests.cs:205, PostgreSqlIntegrationTests.cs:402`. |
| PostgreSqlIntegrationTests | `RealSignalR_ExtensionVersusExpiry_And_LostLifecycleNotifications_ReconcileSafely` | Failed | Failed | Audit extension | `DbUpdateException` / `23503 audit_logs_user_id_fkey`. Actor control passed. `PostgreSqlIntegrationTests.cs:1337`. |

| Category | Expected behavior | Root cause or required investigation | Applicable owners |
|---|---|---|---|
| Receipt | Durable idempotent receipt, followed by one terminal result after reconnect. | `Services.cs:865` rejects `ACKNOWLEDGED` before persistence. Existing contract mismatch in both parents. | K03 / R01 |
| Deadline | Reject late success and settle the command. Current documented policy is `UNKNOWN` for a dispatch attempt. | `Services.cs:921` accepts ordinary `DISPATCHED` results before the sweep and `CommandLifecycleBackgroundService.cs:33` excludes `ACKNOWLEDGED`. | K03 |
| Connected | Persist the command-specific result and keep journal replay idempotent. Scenario 0 also tests duplicate, wrong-device and expired inputs. | Current subset passed. Need controlled handler and journal synchronization and an exact per-row failure capture under suite load. | R01 / Integration Tests |
| Task25 | Receipt leaves command incomplete, then one execution records the distinct terminal result. | Receipt rejected. Assertion interrupts a gated execution and `finally` deletes its still-locked journal. Drain the task before teardown. | K03 / R01 / Integration Tests |
| Role matrix | Authorized RESTART receipt is persisted before result processing, with role and session isolation. | Same receipt status mismatch. Earlier authenticated role checks and session start passed before the assertion. | K03 / R01 / Integration Tests |
| Recovery | Replay a proven lock result and persist `SUCCEEDED` and `LOCKED` after retry recovery. | Fixture omits the dispatcher's `SessionRevision`. Agent serializes a null `sessionRevision`, which `ValidateCorrelation` rejects. Hub returns normally on the rejection and the Agent removes the pending entry. | K02 / R01 / K03 |
| Audit race | Concurrent pause and termination preserve exactly-once lifecycle and ledger effects. | Fixture calls a lifecycle service with a missing fixed actor. Verified by the synthetic actor control. | Session / Integration Tests |
| Audit IPC | Paused billing and ordering survive simulated IPC restart and backend failure. | Missing fixed actor fails the transactional session start before IPC coverage. Verified by the synthetic actor control. | Session / R01 / Integration Tests |
| Audit ordering | Stale SignalR ordering and replay reconcile against the current session. | Missing fixed actor fails pause audit write. Verified by the synthetic actor control. | Session / R01 / Integration Tests |
| Audit extension | Extension/termination races and lost lifecycle hints preserve ordering and ledger. | Missing fixed actor fails transactional start before extension. Verified by the synthetic actor control. | Session / Billing / R01 / Integration Tests |

### Independent reproduction and environment

Used the retained linked four-class Release test assembly and its existing fixtures, copied to a disposable run directory. The new runs used three fresh SCRAM databases on a dedicated PostgreSQL 17.11 cluster. The server verified `inet_server_addr()=127.0.0.1`, `inet_server_port()=55710`, `current_user=gcms_k04_owner` and the run-owned data directory. `current_database()` returned the three names below. The module initializer enforced `GAMINGCAFE_TEST_TARGET_DATABASE` against the explicit per-process connection string. The fresh schema SQL matched the retained SHA-256 `A3BF11E04A6F1251DE26CD99E096458F8ACA4EAF01659E343A8B3C6433D04667`. The three migration histories contained the same 18 source migrations, ordered as above. Schema witnesses included pricing quotes, sessions, session payments and events, device status, command and command-log tables, the audit user FK and all four human security revision triggers. The fresh witness found zero users before test fixture setup.

| Database | Scope | Outcome |
|---|---|---|
| `gcms_k04_command_8d7c0fccb14c` | Receipt, both deadline variants, all ConnectedAgent variants, Task 25, Tasks 11–20 and observed-lock replay | 22 passed, 7 failed, 0 skipped. Exit 1. All 22 ConnectedAgent cases passed. |
| `gcms_k04_audit_8d7c0fccb14c` | Four affected PostgreSQL lifecycle cases on the fresh schema | 0 passed, 4 failed, 0 skipped. Exit 1. PostgreSQL logged the same absent audit actor in all four cases. |
| `gcms_k04_actor_8d7c0fccb14c` | Same four cases with only the expected synthetic actor row added to the fresh schema | 4 passed, 0 failed, 0 skipped. Exit 0. |

The fresh targeted run exercised all 24 unique failing identities. Eleven reproduced failures on baseline fixtures. The other thirteen were ConnectedAgent cases that passed in the smaller run, including all eight original mode-specific failures. The targeted run gave the four audit tests a separate database and also ran nine passing ConnectedAgent cases from the original comparison. The actor control reused the same binary and general schema and ran the same four tests, so it isolates the missing actor as their blocker. It also exercised the original lifecycle, IPC, ordering, extension and ledger assertions after the actor was present.

Tests used Development `WebApplicationFactory<Program>` with PostgreSQL and normal JWT validation. DeviceFlow uses TestServer WebSockets and authenticates with tokens for synthetic approved device credentials. PostgreSQL ordering cases use TestServer LongPolling or WebSockets. The fixtures inject simulated IPC or a uniquely named simulated pipe companion and mocked Agent dependencies. The power and suspend interfaces are mocked in the connected-command theory. No physical device command, protected database or shared database was used.

The DeviceFlow and observed-lock fixtures save users before role attachment. `IntegrationTestUser.AttachRoleAsync` saves the association and reloads the user from persistence after the revision triggers run. The JWT issuer uses that revision. `HumanAuthorization` checks the stored revision and loads role and permission state. A test token with an empty permissions claim still receives the authoritative permissions of the assigned role. The failing HTTP operations reached their authenticated command handlers or passed the earlier privileged checks, and the four audit cases fail at stored service actor writes. These observations give no stale JWT signal for the reproduced failures. The station fixture's earlier stale-revision case remains separate. Preserve authoritative role, permission, revision and SignalR behavior.

The audit actor literal `00000000-0000-0000-0000-000000000100` appears in all four methods in both parents. The corresponding historical test and Task 1079 evidence explicitly record the same audit failure for the pause/termination race. Task 7 recorded an earlier audit miss for the stale-ordering test and a later destination-readiness symptom. Current actor control passed both timing-sensitive cases. The four source corrections should provision individual persisted actors with the existing helper and pass their IDs to lifecycle, payment and audit operations. Keep the foreign key, transaction, quote and ledger rules.

### Command and session attribution

- **Receipts and deadline.** Both parent versions of `backend/GamingCafeApi/Services/Services.cs` have the same terminal-result status allowlist and reject `ACKNOWLEDGED`. Task 1103's earlier K03 failures in `JwtAndAuthTests.AcknowledgeCommand_EnforcesWakeScheduledAndDistinctFailureRejectedUnsupportedRules` and `SessionPricingAndLifecycleTests.RemoteCommandsAndAcknowledgements_DoNotAlterActiveOrPausedSessionTimers` already show this symptom. Task 1079 defines a dispatch timestamp as an attempt and gates a separate authenticated receipt event. Reconcile the test expectations with the approved contract before touching the wire protocol. The independently verified HTTP 200 for late success is a separate production gap: ordinary acknowledgement checks `DISPATCHED` without an expiry predicate. The sweep can lose to an acknowledgement that arrives after expiry and before reconciliation. Existing Task 1079 evidence distinguishes `EXPIRED` for queued work from `UNKNOWN` after an attempted dispatch. Confirm handling of historical `ACKNOWLEDGED` rows with K03 before changing a deadline query or assertion.
- **Windows journal.** Task 25 holds the exclusive journal lock while the execution delegate waits for a test-controlled release. Receipt rejection reaches the receipt-state assertion and the cleanup attempts a recursive delete while the task is live. The sharing exception at line 1220 masks the earlier contract failure. Release the gate and await the execution task in test teardown. The ConnectedAgent cases share fixture code that reads the protected journal bytes after a heartbeat barrier while Agent work can finish journal updates or retire the connection asynchronously. The original report only retained sharing and byte-comparison categories for this group. Individual diagnostic attribution and a specific production journal defect remain unverified. `CommandJournal.cs` is identical across both parents. Use a completion and journal-idle witness on test shutdown, verify semantic journal state and exactly-once execution, and keep the cross-process lock.
- **Observed lock replay.** The real dispatcher attaches the current session revision in `SessionCompletionLockDispatcher.cs:126`. The recovery test reconstructs its own completion DTO at `ObservedLockRecoveryTests.cs:543` and leaves that field unset. `AgentWorkerService.cs:891` emits the field as JSON null in success evidence, which fails the positive integer check in `Services.cs:1140`. The fresh and retained runs both recorded the server rejection, the empty pending journal and the command still `DISPATCHED`. Feed the real correlated dispatched DTO to the fixture or populate the authoritative revision in that synthetic invocation and verify recovery through a real reconnect. Treat the Hub returning success to a rejected result as a separate transport issue. The worker currently drops a pending journal entry after an invocation completes, and `AgentHub.cs:632` logs the rejection then returns. This warrants a targeted K02/K03/R01 decision about acknowledgement semantics before any hub/Agent edit. Keep current epoch, device revision, session revision and fresh observation requirements.
- **Quote and money.** The failing DeviceFlow and recovery setup reaches the normal no-quote start path. The PostgreSQL four-case control uses the same default-selection or stored-session snapshot paths as the baseline and passes, including extension and payment assertions. No failing Agent row in this investigation required a signed `QuoteReference`, a persisted `QuoteId` or an explicit rate selection to reach its failing assertion. Test starts omit those fields, and the extension case uses the saved session price/ledger. These results establish fixture-level independence from the pending commercial decision. Quoted starts, explicit rate binding, price snapshot continuity, idempotent payment replay and completion-lock behavior still need full regression upon approval. Source at `Services.cs:1623` consumes a persisted quote when one is provided. Preserve acceptance semantics for supported clients supplying signed references and never silently reprice them.
- **Other device flows.** In the original 87-case inventory the enrollment/credential, heartbeat and other connection checks outside the recorded 24 failures passed in both modes. The corrected STAFF test did too. The standalone focused idempotency and K01 cases remain green only within the earlier focused 38-case modes. The shared-fixture interaction in the full integration assembly is still open. Keep normal parallelization enabled.

### Consolidated remaining scope for owner review

The preceding 20-path proposal carries forward. The rows below group the Agent work by cause and use the exact rows in the failure matrix as their witnesses.

| Exact path | Scope and classification | Minimum proposed correction and impact | Owners and verification |
|---|---|---|---|
| `Tests/IntegrationTests/PostgreSqlIntegrationTests.cs` | Additional, test-only. Four Audit rows. | Replace the four hard-coded actor usages with persisted per-test actors via `IntegrationTestUser.CreateAsync`. Preserves lifecycle checks, trigger/FK enforcement and ledger assertions. | Integration Tests, Session and Billing. Rerun the four tests on an unseeded migrated target, plus focused PostgreSQL in both modes. |
| `Tests/IntegrationTests/ObservedLockRecoveryTests.cs` | Additional, test-only. Recovery row. | Use the real dispatch DTO's `SessionRevision` along with session and device correlation. Preserve retry exhaustion, observation, security and maintenance/ledger assertions. | K02, R01 and Integration Tests. Run the affected case and all six observed-lock cases with journal persistence and genuine reconnect checks. |
| `Tests/IntegrationTests/DeviceFlowHttpTests.cs` | Existing path, expanded test-only scope. Receipt, Deadline, Connected, Task25 and Role matrix rows. | Align expectations with the owner-confirmed receipt and deadline contract, preserve duplicate/authorization coverage, release and await Task 25's gated execution before directory deletion, add a deterministic journal completion/teardown witness when the intermittent failure is isolated. | K03, R01 and Integration Tests. Both transports, before/after deadline, all 22 variants, replay and original 87 in both modes. |
| `backend/GamingCafeApi/Services/Services.cs` | Existing path, conditional production correction for Deadline. | Review transaction-guarded ordinary-result deadline acceptance. Preserve idempotent terminal retries, authoritative dispatch evidence, atomic logs/outbox, and completion fencing. No receipt feature proposal under this gate. | K03, Session and Database as applicable. PostgreSQL before/after deadline, sweep race, duplicate results, and legacy state acceptance. |
| `backend/GamingCafeApi/BackgroundServices/CommandLifecycleBackgroundService.cs` | Additional only if K03 confirms settlement of historical `ACKNOWLEDGED` records. Production. | Apply the approved post-dispatch deadline rule to eligible legacy rows while preserving ordinary queued expiry and completion-lock exclusions. | K03 and Database. Pending/attempted/scheduled/legacy matrix with rollback and one outbox/history entry. |
| `backend/GamingCafeApi/Hubs/AgentHub.cs`, `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs` | Production review candidates. No source scope requested until rejection and compatibility behavior are agreed. Recovery row exposed the transport symptom. | Agree how a rejected result is surfaced and retain retryable journal entries until authoritative acceptance while preserving terminal idempotency, authorization and observation fencing. | K02, K03 and R01. Accepted, duplicate, invalid and superseded result tests, fallback compatibility and real reconnect. |

No additional edit to WPF, Shared DTOs, the journal implementation, database migrations or production security is supported by the Agent evidence. The only two newly proposed immediate tracked paths are the PostgreSQL and observed-lock test classes. The guarded historical release-artifact alternative remains in the earlier checkpoint if the Database Owner prohibits the one-literal historical-source exception.

### Remaining integration gates

- **Quote compatibility.** The 13 `CS1061` diagnostics remain exactly as recorded at lines 1187–1200, all against `PriceCalculationResultDto`. `Tests/BackendTests/SessionPricingAndLifecycleTests.cs` references absent `QuoteReference` at 788:15, 842:36, 866:36, 877:36, 889:43 and 900:36, `QuotedAtUtc` at 789:56, and `TaxPolicy` at 790:15. `Tests/IntegrationTests/SessionManagerHttpTests.cs` references absent `QuoteReference` at 278:54, 291:36, 305:36 and 320:36 and `QuotedAtUtc` at 279:53. Both checked-in UIs require signed references. Pricing, Session, Frontend and Shared DTO owners need the deployed supported-client decision before a persisted-`QuoteId` cutover or signed-reference intake bound to the same authoritative persisted quote and selected rate.
- **Database.** Explicit Database Owner authorization remains required for admitting `SESSION_TRANSFERRED` to the existing event CHECK in `Database/Scripts/09_pricing_snapshot_and_quotes.sql`. Protected-local path C previously hit `23514`; rollback preserved the existing transfer row and security revision. Retain all migration IDs and history records and retest fresh, pinned-upstream and protected-local upgrade paths after the selected correction.
- **Release.** `Deployment/Scripts/ReleasePreflight.ps1:136–167` only checks the four legacy IDs and their block DDL, then returns all parsed IDs. The retained offline probes showed correct 18-ID artifact rejected at position 3, the four-entry artifact accepted, and duplicate, unexpected and misordered tails accepted. A swapped prefix and missing required DDL were rejected. Resource verification at lines 219–229 checks a fixed list and omits `09_pricing_snapshot_and_quotes.sql`. With Release and Database approval, compare the exact count, full IDs and full order against the independent 18-ID inventory above, keep DDL checks bound to their matching migrations, add the pricing resource parity check and retain artifact integrity and safety gates. Exercise missing, duplicate, unexpected, misordered and truncated cases on disposable artifacts and verify packaging locally. No deployment.
- **Implementation sequence.** Review the consolidated test-only and K03 scopes. Correct and verify the fixture actors, revision and teardown first. Resolve quote and deadline/receipt contracts. Apply the approved historical strategy and then finalize preflight for the authorized migration inventory. Run the standard solution builds, integrated normal and sequential regression, security and financial acceptance, all three PostgreSQL installation paths and packaging validation. Reconcile the exact final manual inventory for human staging and commit review. Phase 4C remains gated.

### Git and cleanup verification

The staged name/status list matches all 150 automatically staged entries recorded above in exact order. Only `Tests/IntegrationTests/PackagedMigrationTests.cs` and `Tests/IntegrationTests/StationMigrationTests.cs` are unmerged, each with stages 1, 2 and 3. The same ten manual worktree paths match the preceding porcelain inventory, including the already-modified report. No additional untracked repository artifacts appeared. `git diff --check` and the marker scan of the manually reconciled paths were clear. The integration index SHA-256 is `5DAED14BB669D91BFC1BFD479F6B378C3BBC5F833D5709041AB13C5D632F2818`.

The original `Dev-kar` is clean at the protected SHA, with logical index fingerprint `7b4bfe642f23727b618754c74953e056544e33ff`, raw index SHA-256 `7D4CA7D20205B8777BFCB7691D16C6422D2A8DD6724D6A1140E2B38E57105CA1` and report SHA-256 `3CA1397E10EED409DABC02D2592410A572A652CC6679DB9279FA275D10C5D80B`. Backup refs resolve to `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `9066f3cee59feba29bf5ee0de2d14b1a8f65e9ec` respectively. No merge restart, fetch, staging, commit, push or merge back was performed.

The restricted sandbox launch failed to start PostgreSQL on port 55701, and its data directory was removed after `pg_isready` exit 2. The fresh scratch cluster stopped on port 55710, `pg_isready` exited 2, and the verified data directory, copied harness binaries and synthetic fixture scratch were removed, including the leftover Task 25 journal after its test host exited. The prior triage server log records shutdown on 53929, and probes against 53929, 61170 and 49832 returned no response. Raw synthetic TRX, schema and log evidence from the new run remain outside the repository in `%TEMP%/gcms-k04-regression-8d7c0fccb14c`. The pre-existing triage artifacts in `%TEMP%/gcms-k04-agent-triage-b1a26c537b66` were retained as historical evidence.

### Complete Agent identifier inventory

All identifiers have the namespace `GamingCafe.IntegrationTests`. The class heading and method with parameters uniquely identify each discovered case. Original mode outcomes are derived from the checkpoint's exact failure inventory.

#### DeviceFlowHttpTests

| Exact test method and parameters | Parallel | Sequential |
|---|---|---|
| `Register_RepeatedIdentityRemainsPending` | Passed | Passed |
| `PendingList_ApprovalAndAudit_UseAuthenticatedOperator` | Passed | Passed |
| `EnrollmentNotification_FollowsPersistedDeviceAndCredentialState(action: "approve", registrationStatus: "APPROVED", credentialStatus: "ACTIVE")` | Passed | Passed |
| `EnrollmentNotification_FollowsPersistedDeviceAndCredentialState(action: "reject", registrationStatus: "REJECTED", credentialStatus: "REVOKED")` | Passed | Passed |
| `EnrollmentNotification_FollowsPersistedDeviceAndCredentialState(action: "revoke", registrationStatus: "REVOKED", credentialStatus: "REVOKED")` | Passed | Passed |
| `InventoryAndDashboard_UseConfiguredHeartbeatGraceAfterDisconnect` | Passed | Passed |
| `Reject_PreventsTokenIssue` | Passed | Passed |
| `PendingReview_RequiresAdminAndCommitsOnlyOneCompetingDecision` | Passed | Passed |
| `Resubmission_OnlyCurrentRevisionCanApproveOrRejectTheSameIdentity` | Passed | Passed |
| `PendingReview_RejectsStaleDatabaseWriterAndPreservesWinningCredential` | Passed | Passed |
| `Revoke_DisconnectsAgentAndInvalidatesHttpToken` | Passed | Passed |
| `HubAndHttp_RecheckCredentialWhileEnrollmentIsStillApproved` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "LOCK", scenario: 0)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "UNLOCK", scenario: 0)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "GET_STATUS", scenario: 0)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "SHUTDOWN", scenario: 0)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "RESTART", scenario: 0)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "SLEEP", scenario: 0)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "HIBERNATE", scenario: 0)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "LOCK", scenario: 1)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "UNLOCK", scenario: 1)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "SHUTDOWN", scenario: 1)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "RESTART", scenario: 1)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "SLEEP", scenario: 1)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "HIBERNATE", scenario: 1)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "SLEEP", scenario: 2)` | Passed | Passed |
| `Ack_Duplicate_IsIdempotent_AndHistoryIncludesRequester(commandType: "HIBERNATE", scenario: 2)` | Passed | Passed |
| `ExpiredDelivery_IsNotExecuted_AndIsReportedInHistory` | Passed | Passed |
| `Dispatch_OfflineDevice_Behaviour_AndBulkAuthorization` | Passed | Passed |
| `Ack_HttpPublishesAcceptedTransitionOnly_AndLegacyAcknowledgedCannotComplete` | Passed | Passed |
| `AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "SUCCEEDED", error: null)` | Failed | Failed |
| `AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "FAILED", error: "Agent execution failed")` | Failed | Failed |
| `CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: False)` | Failed | Failed |
| `CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: True)` | Failed | Failed |
| `WakeDispatch_ReconnectionObservesDeviceWithoutClaimingPacketCausedPowerOn` | Passed | Passed |
| `SingleDispatch_ReportsOfflineAndWakeUsesItsOwnPath` | Passed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "GET_STATUS", scenario: 0)` | Passed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "RESTART", scenario: 3)` | Passed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SHUTDOWN", scenario: 3)` | Passed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "GET_STATUS", scenario: 3)` | Failed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "UNLOCK", scenario: 3)` | Passed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "LOCK", scenario: 3)` | Passed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 2)` | Passed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SLEEP", scenario: 2)` | Passed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 1)` | Failed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SLEEP", scenario: 1)` | Failed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "RESTART", scenario: 1)` | Passed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SHUTDOWN", scenario: 1)` | Failed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "UNLOCK", scenario: 1)` | Passed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "LOCK", scenario: 1)` | Failed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 0)` | Failed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SLEEP", scenario: 0)` | Passed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "RESTART", scenario: 0)` | Passed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SHUTDOWN", scenario: 0)` | Passed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "UNLOCK", scenario: 0)` | Failed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "LOCK", scenario: 0)` | Passed | Failed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SLEEP", scenario: 3)` | Passed | Passed |
| `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 3)` | Passed | Passed |
| `CommandAcknowledgement_RejectsCrossDeviceIdentityAndPreservesCommand` | Passed | Passed |
| `BackgroundTimeout_PreservesUncertainOutcomesAndRejectsLateAcknowledgements` | Passed | Passed |
| `Cleanup_FailsOnlyExpiredUnfinishedDispatches_AndIsIdempotent` | Passed | Passed |
| `Tasks11To20_EnforcesRoleMatrixErrorsPowerSessionIsolationAndK03R01Lifecycle` | Failed | Failed |
| `Task25_FailingCommandEndToEndAcceptance_AgentExecutorJournalToPostgresAndDistinctTerminalStatuses` | Failed | Failed |

#### IntegrationWorkflowTests

| Exact test method and parameters | Parallel | Sequential |
|---|---|---|
| `DeviceProof_RequiresApprovedIdentityAndMatchingKey_AndConsumesChallengeOnce` | Passed | Passed |
| `CompleteDeviceLifecycle_FromRegistrationToApprovalAuthHeartbeatAndRevocation` | Passed | Passed |

#### ObservedLockRecoveryTests

| Exact test method and parameters | Parallel | Sequential |
|---|---|---|
| `EndToEnd_ObservedLockAcknowledgement_Idempotency_AdminVisibility_AndBillingIndependence` | Passed | Passed |
| `RecoverableIpcFailure_SchedulesRetry_AndBackendRestartAcceptsDelayedOrReplayedAck` | Passed | Passed |
| `NewerSessionStart_SupersedesDelayedOrOutOfOrderLockAck_AndPreservesUnlockedStateAndSingleSession` | Passed | Passed |
| `SessionTransfer_And_CredentialRevocation_ProtectCommandsAndDesiredState` | Passed | Passed |
| `RetryExhaustion_MaintenancePreservation_AndRealAgentWorkerRecoveryWorkEndToEnd` | Failed | Failed |
| `ConcurrentSessionStart_DuringInFlightCompletionLockIpc_DeterministicallySupersedesAndRecoversUnlockedSession` | Passed | Passed |

#### PostgreSqlIntegrationTests

| Exact test method and parameters | Parallel | Sequential |
|---|---|---|
| `RealSignalR_AgentReconcilesStaleEventsAndReplayedOrderingWithCurrentSession` | Failed | Failed |
| `MaintenanceOutbox_ActualOfflineLeaseSurvivesRestartAndRetriesIdempotently(sessionStatus: "PAUSED")` | Passed | Passed |
| `MaintenanceOutbox_ActualOfflineLeaseSurvivesRestartAndRetriesIdempotently(sessionStatus: "ACTIVE")` | Passed | Passed |
| `MaintenanceOutbox_ActualOfflineLeaseSurvivesRestartAndRetriesIdempotently(sessionStatus: "COMPLETED")` | Passed | Passed |
| `MaintenanceAudit_RetryIsIdempotent_AndUsesAuthenticatedDevice` | Passed | Passed |
| `HealthEndpoint_ConnectsToRealPostgreSql_AndReturnsHealthy` | Passed | Passed |
| `ConcurrentPauseAndTermination_UseLifecycleServicesAndPreserveLedger` | Failed | Failed |
| `PostgreSql_SessionTransitionsPreserveTimersAndRejectStaleWrites` | Passed | Passed |
| `PostgreSql_NetworkTypes_SessionLifecycle_InvoicePayment_And_TransactionRollback` | Passed | Passed |
| `Customers_AdminCanCreateSearchAndDeactivate_StaffCanOnlyRead` | Passed | Passed |
| `UnknownDeviceJwt_IsUnauthorizedFromAdminSessionsController` | Passed | Passed |
| `ValidDeviceJwt_IsForbiddenFromAdminSessionsController` | Passed | Passed |
| `PostgreSql_ConcurrentCashConfirmation_WithSeparateTransactions_PreventsDoublePayment` | Passed | Passed |
| `PostgreSql_MaintenanceMode_BlocksNewSession_WithoutDestroyingActiveSession` | Passed | Passed |
| `PostgreSql_PausedSession_RealIpcRestart_BackendOutage_And_InterruptedOrdering_PreserveBilling` | Failed | Failed |
| `RealSignalR_ExtensionVersusExpiry_And_LostLifecycleNotifications_ReconcileSafely` | Failed | Failed |

## Audit actor fixture correction and command contract reconciliation — 2026-12-09

### Tracked fixture correction

The four fixed-ID audit actors in `Tests/IntegrationTests/PostgreSqlIntegrationTests.cs` now come from `IntegrationTestUser.CreateAsync`. Each test persists its own ADMIN and passes that resulting ID through the existing lifecycle, billing and audit calls. The helper saves the role association and reloads the persisted user. The three tests that already have a cancellation token pass it through. The patch has four replacements. The test assertions and production inputs are unchanged.

| Corrected test | Fresh PostgreSQL result |
|---|---|
| `ConcurrentPauseAndTermination_UseLifecycleServicesAndPreserveLedger` | Passed |
| `PostgreSql_PausedSession_RealIpcRestart_BackendOutage_And_InterruptedOrdering_PreserveBilling` | Passed |
| `RealSignalR_AgentReconcilesStaleEventsAndReplayedOrderingWithCurrentSession` | Passed |
| `RealSignalR_ExtensionVersusExpiry_And_LostLifecycleNotifications_ReconcileSafely` | Passed |

The linked Release harness rebuilt the changed integration tests against the retained Release API, Agent and Shared binaries. Build completed with zero errors and one MSBuild assembly reference warning (`MSB3277` for ProtectedData). The original dependency and runtime manifests were retained for test execution. A synthetic PostgreSQL 17.11 cluster verified host `127.0.0.1`, port `52472`, role `gcms_k04_owner` and the new data directory. `gcms_k04_audit_fe8d153b905f` used the exact 18-migration artifact and a zero-user starting schema, with the audit user FK and four human revision triggers verified. No synthetic actor row was preseeded. All four tests passed with the actual tracked fixture edits, with zero skips. The command baseline ran on separate database `gcms_k04_command_fe8d153b905f`. All seven selected cases reproduced their prior results.

### Command contract findings

The fixture-only probes ran on independently initialized databases on a second guarded PostgreSQL 17.11 cluster (`127.0.0.1:60272`, `gcms_k04_owner`, suffix `fc628edee73c`). Each database used the same 18-migration SQL and normal host authorization. The variant project emitted MSBuild reference warnings `MSB3246` and `MSB3277` with zero compile errors. It used simulated Agent and IPC flows and the retained product binaries.

| Area | Fresh evidence | Reconciliation and owner scope |
|---|---|---|
| Receipt and lifecycle | Both `AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand` variants returned 404 for the receipt. `Tasks11To20_EnforcesRoleMatrixErrorsPowerSessionIsolationAndK03R01Lifecycle` expected `ACKNOWLEDGED` and read `DISPATCHED`. Both protected parents reject `ACKNOWLEDGED` in the ordinary result allowlist. | Preserve the existing status semantics under Task 1079. `DISPATCHED` represents an attempt. An independently durable receipt would require authenticated attempt identity and an approved R01/K03/A02 contract. Confirm which legacy assertions to reconcile, then preserve authorization, reconnect replay and idempotent terminal-result coverage. |
| Deadline settlement | The original `received: False` case expected 404 and received HTTP 200 before settlement. The `received: True` variant timed out polling for `EXPIRED`. All three checked-in `CommandDeadlineOutcomeTests` passed, including both forced writer orders and atomic state/history/outbox reconciliation. | Current tested behavior is first commit wins between ordinary acknowledgement and the deadline sweep. The sweep settles undelivered `PENDING` as `EXPIRED` and unconfirmed attempted or scheduled commands as `UNKNOWN`. The hosted sweep excludes historical `ACKNOWLEDGED` rows. A strict time fence would change the behavior explicitly exercised by the existing first-commit test. K03 must decide the cutoff and legacy-row settlement before a production or expectation change. A caller-supplied execution timestamp alone is insufficient evidence. |
| Task 25 journal cleanup | Baseline teardown threw `IOException` deleting the exclusive journal lock. The disposable variant released its execution gate and awaited its task in a `finally` while the fixture still owned the hub. The journal directory was cleaned and the original `ACKNOWLEDGED` versus `DISPATCHED` assertion surfaced. | The verified test-only correction belongs in `Tests/IntegrationTests/DeviceFlowHttpTests.cs`. It preserves the journal's exclusive lock and the existing assertion. The receipt decision governs the still-failing lifecycle expectation. Review with Integration Tests, K03 and R01. |
| Observed-lock replay | Baseline `RetryExhaustion_MaintenancePreservation_AndRealAgentWorkerRecoveryWorkEndToEnd` expected `SUCCEEDED` and found `DISPATCHED`. The disposable variant consumed the actual dispatched `SessionCompletionLockDto`, asserted a positive `SessionRevision`, and passed the complete test. A reconstructed DTO had omitted that revision, which produced JSON null and failed Backend correlation validation. | The verified fixture correction belongs in `Tests/IntegrationTests/ObservedLockRecoveryTests.cs` with K02/R01 and Integration Tests. Continue separate K02/K03/R01 review of server rejection versus transport completion. The Hub returns on a rejected result and the Agent can mark that journal item acknowledged. Specify how retryable, accepted, duplicate and permanently rejected outcomes are surfaced while preserving authorization, revision and observation fences. The isolated pass exercises replay using the existing test connection. A genuine reconnect remains a separate verification case. |

The disposable fixture variants are evidence for targeted scope review. The only tracked test edit in this turn is the four-actor patch. The prior Agent mode counts remain a baseline and the 13 quote compiler failures still block the normal full solution suite. The pending supported-client quote decision, explicit Database Owner historical-script decision and Release/Database Owner preflight decision remain open. Commercial pricing and financial flows continue to use their existing production implementation.

### Index and cleanup

The pinned integration merge remains open at `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `8ac892e32aa8c941824bd8633238fc5b90c37087`. The index keeps 150 automatically staged paths and the same two unmerged fixtures, with SHA-256 `5DAED14BB669D91BFC1BFD479F6B378C3BBC5F833D5709041AB13C5D632F2818`. `PostgreSqlIntegrationTests.cs` is now `MM` due to its existing automatically staged merge version and the four unstaged fixture changes. The other ten manual paths remain as recorded. Original `Dev-kar` was clean at its protected HEAD, with its raw index and report SHA-256 and both backup refs matching the prior checkpoint. No new commit or staging occurred.

Both scratch PostgreSQL clusters stopped, both loopback readiness checks returned exit 2, and their verified data directories were removed. Copied test binaries, build outputs and synthetic journals were removed. The synthetic results and logs remain outside the repository in `%TEMP%/gcms-k04-fixture-run-fe8d153b905f` and `%TEMP%/gcms-k04-command-control-fc628edee73c`. The disposable project definitions, variant sources and build logs are in `%TEMP%/gcms-k04-fixture-b15d5fb1ee88`. No shared database or physical device was involved.

## Verified Agent fixture corrections and final K03 contract decision checkpoint — 2026-12-09

### Fixture changes and authorization

The current Jira brief authorizes the validated fixture edits. `Tests/IntegrationTests/ObservedLockRecoveryTests.cs` and the existing `Tests/IntegrationTests/DeviceFlowHttpTests.cs` path were edited only for those fixture purposes. No separate module-owner sign-off, command policy change or protocol change was supplied. The four completed audit-actor corrections in `Tests/IntegrationTests/PostgreSqlIntegrationTests.cs` were preserved, with a separately persisted ADMIN per test and the existing role and authorization helper.

- `ObservedLockRecoveryTests.RetryExhaustion_MaintenancePreservation_AndRealAgentWorkerRecoveryWorkEndToEnd` subscribes to the actual completion-lock dispatcher message before ending the second session. It selects the message by that session, verifies a positive `SessionRevision` and passes the original DTO through the existing execution and replay path. It uses the server-issued command ID and correlation, device and session IDs, revision and deadline. The persisted `SUCCEEDED` and `LOCKED` checks, retry exhaustion, maintenance and financial invariance assertions remain in place. Replay still runs over the fixture's existing connection.
- `DeviceFlowHttpTests.Task25_FailingCommandEndToEndAcceptance_AgentExecutorJournalToPostgresAndDistinctTerminalStatuses` releases the execution gate and awaits `runTask` in a `finally` while the hub is still in scope. Outer scratch-directory cleanup then runs after the journal releases its lock. The receipt wait and all assertions are unchanged. No task exception is suppressed. The focused test exits with the underlying assertion at line 1143, expected `ACKNOWLEDGED` and actual `DISPATCHED`. The prior fixture's deletion `IOException` does not occur for this case.

### Command contract scope and decision matrix

The source and existing K03 evidence establish the current implementation. Task 1079 documents terminal outcomes and safe expiry/retry behavior, with receipt and late-result rules still under owner review. There is no new owner-approved contract in this checkpoint.

| Decision | Current behavior and existing requirement | Reproduced evidence | Technical proposal, classification and exact paths | Compatibility, decision owner and regression |
|---|---|---|---|---|
| A. Ordinary receipt acceptance | The API persists `PENDING` or `DISPATCHED` and its dispatch audit before the send. `DISPATCHED` records a send attempt. The ordinary result allowlist rejects `ACKNOWLEDGED`. Task 1079 identifies separate receipt and execution milestones as approval-gated. `LOCK` and `RESTART` share this rule. | Task 25 exposes the intermediate-status mismatch after cleanup. Prior source evidence and focused runs show the same mismatch for `RESTART` and duplicate receipt HTTP 404 for the two receipt variants. | Confirm terminal-result-only behavior and then reconcile those assertions in `Tests/IntegrationTests/DeviceFlowHttpTests.cs`, `Tests/BackendTests/JwtAndAuthTests.cs` and `Tests/BackendTests/SessionPricingAndLifecycleTests.cs`. Test-only under that selection. A separately authenticated new receipt protocol is outside the fixture scope. | K03 with R01 and A02 must confirm the supported contract. Recheck dispatch history, authorized device, inactive or cross-device rejection, replay, duplicate terminal acknowledgements and existing clients. |
| B. Ordinary late success | A correlated result for an ordinary `DISPATCHED` command may be committed before the sweep even when `ExpiresAt` has passed. Identical committed results remain idempotent; a conflicting result after settled `UNKNOWN` is rejected. Agent execution still checks the deadline. | `CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: False)` previously returned 200 on late pre-settlement acknowledgement. The deterministic deadline test verifies both writer orders. | Keep the current result and authorization path until K03 decides if and when evidence could reconcile a late outcome. Any approved change is production in `backend/GamingCafeApi/Services/Services.cs`, verified in `Tests/IntegrationTests/CommandDeadlineOutcomeTests.cs` and `Tests/IntegrationTests/DeviceFlowHttpTests.cs`. | K03/R01. A stricter result policy can change outcomes for delayed HTTP fallback and reconnecting Agents. Verify pre- and post-settlement results, duplicate replay, malformed evidence and no duplicate side effects. |
| C. Strict cutoff versus first commit wins | The hosted deadline sweep uses the existing concurrency guard. First successful commit controls the terminal outcome and its matching history/outbox writes. `PENDING` becomes `EXPIRED`; attempted or scheduled ordinary work becomes `UNKNOWN` when the sweep wins. The current regression requires both writer orders. | Both `DeadlineAndAcknowledgement_FirstCommitWinsWithoutPartialDeadlineWrites` variants and `Reconciliation_PersistsTruthfulOutcomeAndOneRefreshEvent_AndRollsBackTogether` passed. | Preserve the current settlement behavior. A strict cutoff would need explicit K03 approval and a lock-consistent comparison in `backend/GamingCafeApi/Services/Services.cs`, with a matching review of `backend/GamingCafeApi/BackgroundServices/CommandLifecycleBackgroundService.cs` and `Tests/IntegrationTests/CommandDeadlineOutcomeTests.cs`. Production if chosen. | K03 with Database and R01 review. Verify boundary time, concurrent writers, optimistic rollback, one audit/history result and outbox event, retry idempotency, and completion-lock exclusion. |
| D. Historical `ACKNOWLEDGED` settlement | Legacy schema permitted `ACKNOWLEDGED` independently of type and older source copied the submitted status directly. Current ordinary result intake and reconnect recovery exclude these rows. The hosted sweep also excludes them. The same-device reservation sweep in `Repositories.cs:388` can settle an expired row as `UNKNOWN` during a reservation transaction. The prior deadline fixture's `received: True` waits for an unreachable `EXPIRED` outcome. | A synthetic historical GET_STATUS case timed out. No deployed row count, type distribution or active client dependence was established. | If confirmed, settle expired eligible legacy ordinary rows to `UNKNOWN` using existing atomic history/outbox handling. Review `backend/GamingCafeApi/BackgroundServices/CommandLifecycleBackgroundService.cs` and `backend/GamingCafeApi/Repositories/Repositories.cs`; add targeted checks in `Tests/IntegrationTests/CommandDeadlineOutcomeTests.cs` and reconcile `Tests/IntegrationTests/DeviceFlowHttpTests.cs`. Production only after owner decision. | K03 and Database to define compatibility and eligible historical state. Preserve original receipt history, prohibit re-execution by default and verify one state/log/outbox commit, rollback, repeat sweep, power reservations and completion-lock isolation. |
| E. Rejected-result reporting | HTTP distinguishes credential/identity denial (403), service rejection (404) and accepted result (200). Hub identity mismatch throws a generic exception and obsolete authorization aborts. A service rejection logs `COMMAND_ACK_REJECTED` and returns normally from the void Hub call. The Agent treats a normal invocation as delivered. HTTP fallback accepts only success status and uses bounded transient retries. | Prior observed-lock run showed the command still `DISPATCHED` while the rejected result disappeared from the pending enumeration. The receipt checks demonstrate the HTTP/Hub rejection difference. | Propose an explicit accepted/duplicate versus rejected disposition using `backend/GamingCafeApi/Hubs/AgentHub.cs` and `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs`. If a versioned payload or HTTP behavior is selected, review `client/GamingCafeClientShared/DTOs/SharedDtos.cs`, `client/GamingCafeClientAgent/Communication/ApiClient.cs` and `backend/GamingCafeApi/Controllers/DeviceControllers.cs`. Conditional production scope. | K03/R01 with K02 and security review. Decide compatibility for older void callers and mixed versions, response redaction, retryability, and bounded fallback. Verify accepted and repeated results, stale/wrong credentials, explicit rejection and disconnected transport. |
| F. Observed-lock replay and journal retention | The correlated completion result is revalidated against current session/device fences and observed state. Identical accepted outcomes are idempotent under existing checks. The journal stores intent/result, and marking it acknowledged leaves durable history while removing the item from the pending set. Hub transport completion alone can currently trigger that mark. | The test using the dispatched DTO passed independently with its existing replay assertions. Prior missing-revision control was rejected by the server. The standalone journal cases passed. | The test-only DTO repair is complete in `Tests/IntegrationTests/ObservedLockRecoveryTests.cs`. Any production retention change belongs in `client/GamingCafeClientAgent/Agent/AgentWorkerService.cs`; `client/GamingCafeClientAgent/Commands/CommandJournal.cs` is conditional if durable disposition is needed. Coordinate with the Hub decision. | K02/K03/R01. Retain unaccepted retryable outcomes without unbounded retries. Define permanent rejection handling that preserves history and prevents re-execution. Verify actual reconnect, stale and valid revision/epoch, duplicate result, terminal persistence, bounded fallback and simulated restart. |

Legacy type and audit evidence. `Database/Scripts/01_schema.sql:174–175` allowed the status for `WAKE`, `SHUTDOWN`, `RESTART`, `SLEEP`, `HIBERNATE`, `LOCK` and `GET_STATUS`. `05_command_types_patch.sql` later added `UNLOCK` and five session signaling types, with no type/status pairing. `11_command_lifecycle.sql` retains the status and event values. The pre-`d85a30d` result handler stored `ack.Status.ToUpper()` without a type-specific receipt check. This identifies schema eligibility and historical intake, while actual affected deployed rows remain unknown. Current history shows `AcknowledgedAt` only from the marked Agent-receipt event. Dispatch audit attribution and guarded result rejection remain enforced. The manual maintenance SQL only targets `DISPATCHED`; it was not executed.

### Remaining integration scope

The prior 20-path table and the two later integration fixture paths form the same 22-path proposed inventory. `backend/GamingCafeApi/Controllers/SessionsController.cs` is conditional. The K03 matrix records exact candidate paths for targeted owner review and grants no additional source scope. The 13 `CS1061` quote compiler diagnostics still block the normal full solution suite. Preserve persisted `QuoteId` as authoritative and obtain the supported-client decision for signed `QuoteReference` and explicit `rateId` binding. The historical `Database/Scripts/09_pricing_snapshot_and_quotes.sql` exception still needs explicit Database Owner authorization. The 18-ID complete ordered inventory and artifact integrity correction in `Deployment/Scripts/ReleasePreflight.ps1` still need Release and Database Owner authorization. The next integrated gate is the owner-approved source work followed by full regression, all three migration paths, local packaging and manual staging review.

### Targeted and complete Agent inventory regression

The linked Release harness restored from the local package cache and rebuilt the current test source. It reused the retained Release API, Agent and Shared assemblies and runtime manifest. `dotnet build <linked-project> -c Release --no-restore --nologo -v:q` completed with zero errors, one `MSB3277` ProtectedData reference warning and elapsed 4.31 seconds. The separate journal class ran against the existing Release Agent test binary. Its test source has no diff against protected HEAD.

All six integration selections used a fresh SCRAM database on PostgreSQL 17.11 at `127.0.0.1:58487` with `current_user=gcms_k04_owner`. Database names were `gcms_k04_<selection>_44b5769a4a6e`. The actual data directory matched the run-owned directory before execution. The module initializer enforced `GAMINGCAFE_TEST_TARGET_DATABASE` and the explicit connection. Each database started with zero users and the same ordered 18 EF migrations, including the audit FK and all four human security revision triggers. Development TestServer and simulated Agent/IPC exercised the existing authentication and command paths. Power and suspend calls in the status theory were mocked.

The integration invocations used the following command and filters. Sequential additionally supplied `/Settings:<run>/sequential.runsettings` with `xUnit.ParallelizeTestCollections=false`. Other selections used the normal default. `<run>` is `%TEMP%/gcms-k04-final-44b5769a4a6e`.

```text
dotnet vstest <run>/testbin/GamingCafe.IntegrationTests.dll "/TestCaseFilter:<filter>" "/Logger:trx;LogFileName=<selection>.trx" "/ResultsDirectory:<run>"
audit: FullyQualifiedName~ConcurrentPauseAndTermination_UseLifecycleServices|FullyQualifiedName~PostgreSql_PausedSession_RealIpcRestart|FullyQualifiedName~RealSignalR_AgentReconcilesStaleEvents|FullyQualifiedName~RealSignalR_ExtensionVersusExpiry
recovery: FullyQualifiedName~RetryExhaustion_MaintenancePreservation
journal: FullyQualifiedName~Task25_FailingCommand
deadline: FullyQualifiedName~CommandDeadlineOutcomeTests
parallel and sequential: FullyQualifiedName~DeviceFlowHttpTests|FullyQualifiedName~IntegrationWorkflowTests|FullyQualifiedName~ObservedLockRecoveryTests|FullyQualifiedName~PostgreSqlIntegrationTests
dotnet vstest <build>/journalbin/GamingCafe.Agent.Tests.dll "/TestCaseFilter:FullyQualifiedName~CommandJournalTests" "/Logger:trx;LogFileName=journal-unit.trx" "/ResultsDirectory:<build>"
```

`<build>` is `%TEMP%/gcms-k04-final-build-fdaed4b53248`. Test-run wall times below come from the invocation stopwatch; each selection had zero skips.

| Selection | Pass / fail | Exit | Wall time |
|---|---:|---:|---:|
| Four audit actors | 4 / 0 | 0 | 21.105 s |
| Observed-lock replay, isolated | 1 / 0 | 0 | 16.809 s |
| Task 25, isolated | 0 / 1 | 1 | 12.133 s |
| Deadline settlement class | 3 / 0 | 0 | 16.303 s |
| Journal unit class | 5 / 0 | 0 | 7.884 s |
| Agent inventory, parallel | 79 / 8 | 1 | 60.711 s |
| Agent inventory, sequential | 81 / 6 | 1 | 71.438 s |

Every one of the 87 historical test identities matches both new TRX inventories exactly. The two prior runs remain historical evidence (69/18 and 65/22). The fresh union has 8 failing identities, 6 failed in both modes, 2 failed only in parallel, 0 failed only sequentially and 79 passed in both. Sixteen of the original 24 failure identities passed in both fresh runs, including the five corrected audit and observed-lock cases. The other eleven had previously shown intermittent ConnectedAgent failures. The two now-reproduced journal byte comparisons were also in the original union. Eleven other ConnectedAgent identities passed in both modes in this checkpoint and remain subject to intermittent failure in broader runs.

| Class | Parallel pass / fail | Sequential pass / fail |
|---|---:|---:|
| DeviceFlowHttpTests | 55 / 8 | 57 / 6 |
| IntegrationWorkflowTests | 2 / 0 | 2 / 0 |
| ObservedLockRecoveryTests | 6 / 0 | 6 / 0 |
| PostgreSqlIntegrationTests | 16 / 0 | 16 / 0 |

| Exact failing identity | Parallel result | Sequential result |
|---|---|---|
| `DeviceFlowHttpTests.AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "FAILED", error: "Agent execution failed")` | HTTP 404 on duplicate receipt (DeviceFlowHttpTests.cs:601) | HTTP 404 on duplicate receipt (DeviceFlowHttpTests.cs:601) |
| `DeviceFlowHttpTests.AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "SUCCEEDED", error: null)` | HTTP 404 on duplicate receipt (DeviceFlowHttpTests.cs:601) | HTTP 404 on duplicate receipt (DeviceFlowHttpTests.cs:601) |
| `DeviceFlowHttpTests.CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: False)` | Expected HTTP 404, received 200 (DeviceFlowHttpTests.cs:657) | Expected HTTP 404, received 200 (DeviceFlowHttpTests.cs:657) |
| `DeviceFlowHttpTests.CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: True)` | Polling timed out with TaskCanceledException (DeviceFlowHttpTests.cs:665) | HTTP 500 during canceled history poll (DeviceFlowHttpTests.cs:662) |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "HIBERNATE", scenario: 0)` | Protected journal bytes differ at position 62 (DeviceFlowHttpTests.cs:831) | Passed |
| `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SHUTDOWN", scenario: 0)` | Protected journal bytes differ at position 62 (DeviceFlowHttpTests.cs:831) | Passed |
| `DeviceFlowHttpTests.Task25_FailingCommandEndToEndAcceptance_AgentExecutorJournalToPostgresAndDistinctTerminalStatuses` | Expected ACKNOWLEDGED, received DISPATCHED (DeviceFlowHttpTests.cs:1143) | Expected ACKNOWLEDGED, received DISPATCHED (DeviceFlowHttpTests.cs:1143) |
| `DeviceFlowHttpTests.Tasks11To20_EnforcesRoleMatrixErrorsPowerSessionIsolationAndK03R01Lifecycle` | Expected ACKNOWLEDGED, received DISPATCHED (DeviceFlowHttpTests.cs:1056) | Expected ACKNOWLEDGED, received DISPATCHED (DeviceFlowHttpTests.cs:1056) |

For the received deadline case, the sequential HTTP 500 followed an `OperationCanceledException` during the history poll's authoritative authorization database read. The parallel run exposed cancellation directly while polling the seeded legacy status. This is one test identity and the two diagnostics occurred at different points around the same polling timeout. It supplies no evidence that the authorization decision or revision policy should change.

The two ConnectedAgent failures reached the encrypted byte-equality assertion at line 831 after persisting the expected result. The fixture samples ciphertext after observing the server commit. The Agent can still perform the local `MarkAcknowledgedAsync` save after that commit and re-protect the bytes. The heartbeat barrier does not observe that local journal completion. This is the leading fixture-timing explanation. A future targeted fixture correction in `Tests/IntegrationTests/DeviceFlowHttpTests.cs` should synchronize on durable acknowledgement and check semantic state and execution count, with the journal lock and all existing security checks kept. The current edit scope covers Task 25 teardown.

### Integration integrity and cleanup

The integration branch `integration/Dev-kar-K04-Phase4C-baseline` still has `HEAD=0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `MERGE_HEAD=8ac892e32aa8c941824bd8633238fc5b90c37087`. The exact staged name/status list matches all 150 recorded upstream entries. `PackagedMigrationTests.cs` and `StationMigrationTests.cs` remain the only unmerged files, at stages 1, 2 and 3. Integration index SHA-256 `5DAED14BB669D91BFC1BFD479F6B378C3BBC5F833D5709041AB13C5D632F2818`.

```text
 M Documentation/Verification/Task_1103_K04_Security_Verification.md
MM Tests/BackendTests/BusinessModulesTests.cs
MM Tests/IntegrationTests/AdminSessionSnapshotTests.cs
MM Tests/IntegrationTests/DeviceFlowHttpTests.cs
AM Tests/IntegrationTests/InMemoryDevModeAuthTests.cs
MM Tests/IntegrationTests/ObservedLockRecoveryTests.cs
UU Tests/IntegrationTests/PackagedMigrationTests.cs
MM Tests/IntegrationTests/PostgreSqlIntegrationTests.cs
UU Tests/IntegrationTests/StationMigrationTests.cs
MM backend/GamingCafeApi/Services/BillingService.cs
MM backend/GamingCafeApi/Services/Services.cs
MM client/GamingCafeClientShared/DTOs/SharedDtos.cs
```

The manual source conflict-marker scan and `git diff --check` were clear. There were no untracked repository artifacts. Original `Dev-kar` remains clean at the protected SHA, with raw index SHA-256 `7D4CA7D20205B8777BFCB7691D16C6422D2A8DD6724D6A1140E2B38E57105CA1` and report SHA-256 `3CA1397E10EED409DABC02D2592410A572A652CC6679DB9279FA275D10C5D80B`. `backup/Dev-kar-K04-Phase4B-20261209` remains at `0b97940aff7ffa0e8b506b01db9c579d23e4e517`; `backup/Dev-kar-before-merge` remains at `9066f3cee59feba29bf5ee0de2d14b1a8f65e9ec`. No files were staged or committed during this checkpoint.

The scratch server stopped, `pg_isready -h 127.0.0.1 -p 58487 -t 1` returned 2, and the verified PostgreSQL data directory was removed. Copied binaries, build outputs and synthetic fixture directories were removed. Complete TRX and textual diagnostics remain in the two temp evidence directories. Parallel TRX SHA-256 `4AE052D719BF551E0A61D68A646B100623439D772C167A09F8DBF8CA1A83DE53`; sequential TRX SHA-256 `99BCC31F9A53160EF765A3731089F57C32AA0CBFCA774654F8F7BF35231A9F48`. The investigation used synthetic data and simulation. No shared database, physical hardware or deployment was involved.

## Usage-limit recovery and journal write-order verification — 2026-12-09

### Recovery and authority

The last tracked checkpoint was the K03 matrix and the 79/8 parallel and 81/6 sequential runs. The interrupted continuation completed its disposable warning fix, four targeted selections, both 87-case runs and both stock solution build checks. Automatic approval review initially declined to start the separate PostgreSQL control because the workspace was out of credits. No control process or database was created by that attempt. The recovery check found the workflow's prior PostgreSQL instance stopped, data directory removed and port 65437 unresponsive. No matching test or database process remained. Two synthetic journal directories remained under the identified run root. Their files were fingerprinted before cleanup. Resubmission after the recovery brief started a fresh disposable control.

The protected index and both merge parents were verified before resuming. The recovery brief authorizes the minimum verified test synchronization in the existing DeviceFlow fixture file. The audit-actor, observed-lock and Task 25 teardown edits were preserved. The present source change is confined to the ConnectedAgent theory in `Tests/IntegrationTests/DeviceFlowHttpTests.cs`. A separate owner approval for the pending product contracts remains outstanding.

### Assembly reference investigation

The original disposable linked Release harness (`GamingCafe.IntegrationTests.csproj`, `net10.0-windows`) emitted `MSB3277` from Microsoft.Common.CurrentVersion.targets:2453. The message began “Found conflicts between different versions of "System.Security.Cryptography.ProtectedData" that could not be resolved.” It listed “There was a conflict between "System.Security.Cryptography.ProtectedData, Version=6.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a" and "System.Security.Cryptography.ProtectedData, Version=10.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a".” MSBuild chose 6.0.0.0 because it was primary. The detailed warning identifies the 6.0.0 NuGet compile assembly at `system.security.cryptography.protecteddata/6.0.0/lib/net6.0/System.Security.Cryptography.ProtectedData.dll` and the 10.0.0.0 dependency of the linked `GamingCafe.ClientAgent.dll`. The retained execution binary for ProtectedData was version 10.0.0.0.

Replacing the disposable harness's direct ProtectedData file reference with a 10.0.0 package reference matched the version already selected by the normal Agent and IntegrationTests project graphs. The rebuilt harness exited 0 with zero warnings and errors in 11.49 seconds. Its linked tests run with the retained product binaries and original runtime manifest. Both stock solution configurations were independently built from a disposable source copy with stock project references. Debug exited 1 in 47.98 s and Release exited 1 in 36.90 s. Both reported exactly the 13 existing quote `CS1061` errors and zero warnings, with no MSB3277. No tracked dependencies or project references changed.

A separate disposable probe and a later incremental harness build also emitted `MSB3246` (“Resolved file has a bad image, no metadata, or is otherwise inaccessible. PE image does not have metadata.”). This was separate from ProtectedData MSB3277, absent in both stock outputs, and did not prevent the successful compilation or runtime execution of the probe. The post-fixture harness explicitly compiles the same linked sources. An intermediate rebuild had inadvertently globbed the nested stock copy and was discarded before testing.

### Controlled journal evidence and correction

Both original scenario-zero identities are `DeviceFlowHttpTests.ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SHUTDOWN", scenario: 0)` and the same method with `commandType: "HIBERNATE"`. Their prior parallel diagnostics placed the first encrypted difference at byte offset 62. The journals and identifiers are independently scoped per case. The historical assertion output gives only a short byte window, so the complete old before/after buffers cannot be reconstructed.

The first recovered probe used a typed-options filter registration that never reached its post-commit signal. Both cases timed out in both modes at the probe barrier. That attempt established no journal result. A revised TestServer global Hub filter ran the actual acknowledgement method, held the transport return after the commit, and read the shared journal. Before release the journal had one pending entry for the command. After release a file-replacement notification and a read through the same journal instance observed no pending result. DPAPI decryption showed that the only changed field was `Acknowledged` from false to true. The persisted result, identity and other fields matched. Both controlled cases passed with their original integrity/replay assertions sampled after that write.

| Controlled observation | First differing byte | Length before / after | Structured change |
|---|---|---|---|
| HIBERNATE, normal | 62, B1 to 14 | 934 / 934 | Acknowledged false to true |
| SHUTDOWN, normal | 62, A2 to 23 | 886 / 886 | Acknowledged false to true |
| HIBERNATE, sequential | 62, F8 to 90 | 934 / 934 | Acknowledged false to true |
| SHUTDOWN, sequential | 62, 5C to CF | 886 / 886 | Acknowledged false to true |

This establishes the observed ordering mechanism. Backend terminal status becomes visible before the worker can return from its acknowledgement invocation and finish the local journal's atomic protected-file replacement. The heartbeat witness begins after the fixture may already have sampled the earlier bytes. The controlled observations explain the byte-62 signature and show no serialization, encoding, timestamp or entry corruption in the reproduced transition. The two recovered cleanup leftovers from RESTART scenario 1 and SLEEP scenario 2 were also decryptable and already marked acknowledged with their expected SCHEDULED and UNSUPPORTED results after host exit.

The tracked theory now gives the worker and fixture the same `CommandJournal` instance. After verifying the backend outcome, the fixture uses a bounded file-change notification and checks the command-specific pending state before sampling protected bytes or continuing teardown. The check is registered before reading state, so it also handles completion that precedes watcher startup. Byte equality, expiry detection, exactly-once behavior and all original outcomes remain asserted. No production or protocol file changed. The separate production concern about marking unaccepted Hub results is still governed by decisions E and F.

### K03 decision delta and role-matrix evidence

The six common baseline failures still resolve to the existing K03 matrix rather than six separate production edits. Both receipt variants reach line 601 and receive HTTP 404 for the duplicate receipt. Task 25 reaches line 1143 after cleanup, expecting ACKNOWLEDGED and reading DISPATCHED. The role case reaches line 1056 with the same intermediate status for RESTART. Under current allocation of responsibilities, delivery attempt, protected Agent intent, local journal acknowledgement and terminal server acceptance are distinct. Ordinary LOCK, RESTART and GET_STATUS do not acquire an ACKNOWLEDGED state in the current result path. Wake remains separately observed and SCHEDULED is reserved for accepted shutdown/restart scheduling, so receipt permission cannot be inferred from those behaviors.

For the late-result variants, `received: False` expected 404 and received 200 when acknowledgement committed before settlement. `received: True` seeds a historical ACKNOWLEDGED command and can reach cancellation in history polling instead of EXPIRED. The new full baseline pair yielded HTTP 500 in both modes during the canceled legacy poll. Keep the three earlier passing first-commit-wins and atomic settlement tests as the reference. Decisions B and C require a cutoff and approved evidence rule before changing result admission. Decision D requires the treatment of historical ACKNOWLEDGED rows and compatible history/outbox semantics. No observed deployment inventory is available for legacy rows. Decisions E and F still require agreed rejection, replay and retention behavior across Hub and HTTP clients.

The synthetic role probe verified SecurityRevision 2 for the two active persisted users, equal to the revisions used by the fixture token issuer. SUPER_ADMIN has `commands:dispatch` and `commands:read`; STAFF has `commands:read` and lacks `commands:dispatch`. The preceding anonymous 401s, STAFF dispatch 403 and history 200, device identity denials, SUPER_ADMIN HTTP dispatch, session conflict checks and authenticated RESTART dispatch audit all reached their expected outcomes. The audit row's UserId matched the persisted SUPER_ADMIN. The failure is the later receipt assertion, with no evidence of a role, permission or token revision defect. The existing endpoint roles and Phase 4C boundary remain intact. K03, R01 and A02 still need an explicit decision on which commands, if any, guarantee an authenticated intermediate receipt. The exact candidate paths remain in the prior matrix.

The 22-path scope remains in effect, with `SessionsController.cs` conditional. No additional path is required for the verified fixture fix. Quote compatibility still needs the supported-client decision for signed `QuoteReference`, authoritative persisted `QuoteId` and explicit `rateId` binding. The historical `Database/Scripts/09_pricing_snapshot_and_quotes.sql` exception needs explicit Database Owner authorization for `SESSION_TRANSFERRED`, preserving existing lineage and records. The complete 18-migration preflight in `Deployment/Scripts/ReleasePreflight.ps1` needs Release and Database Owner authorization. The quote compiler errors and owner decisions continue to gate the full integrated suite.

### Recovered and post-correction runs

Each integration selection used a fresh SCRAM database on a private PostgreSQL 17.11 instance. The identities were verified before runs by querying the current database, server address `127.0.0.1`, server port, role `gcms_k04_owner`, server version and disposable data directory. The test module initializer checked the explicit guarded connection and expected database environment variable. Each used the same hash-verified 18-migration SQL and zero-user initialization. The recovered unmodified-test run used port 65437 and suffix `7aa50ed58088`; the first probe and role evidence used 65159 and `8d7904b167e6`; the corrected control used 54209 and `bb2e4d740fbc`; verified fixture runs used 58975 and `e9ef65eb2bbc`. The database pattern was `gcms_k04_<selection>_<suffix>`. TestServer, synthetic credentials and simulated IPC and power operations were used throughout.

All selections used `dotnet vstest <run>/testbin/GamingCafe.IntegrationTests.dll "/TestCaseFilter:<filter>" "/Logger:trx;LogFileName=<selection>.trx" "/ResultsDirectory:<run>"`. Sequential used its own `/Settings:<run>/sequential.runsettings` with `xUnit.ParallelizeTestCollections=false`. Both full modes selected `FullyQualifiedName~DeviceFlowHttpTests|FullyQualifiedName~IntegrationWorkflowTests|FullyQualifiedName~ObservedLockRecoveryTests|FullyQualifiedName~PostgreSqlIntegrationTests`. Journal selectors used `FullyQualifiedName~ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome&DisplayName~<command>&DisplayName~scenario: 0`, OR'd for the pair. The separate class selection used `FullyQualifiedName~DeviceFlowHttpTests`. The role witness filtered `FullyQualifiedName~Tasks11To20_EnforcesRoleMatrixErrorsPowerSessionIsolationAndK03R01Lifecycle`. All durations below are invocation wall time in seconds and all runs had zero skips.

| Selection | Recovered baseline pass / fail and time | After fixture pass / fail and time |
|---|---:|---:|
| SHUTDOWN scenario 0 | 1 / 0, 14.822 s | 1 / 0, 16.124 s |
| HIBERNATE scenario 0 | 1 / 0, 10.909 s | 1 / 0, 9.053 s |
| Pair, normal | 2 / 0, 17.819 s | 2 / 0, 9.708 s |
| Pair, sequential | 2 / 0, 14.637 s | 2 / 0, 9.426 s |
| DeviceFlow class, separate | Included in both 87-case modes | 57 / 6, 40.352 s |
| All 87, parallel | 81 / 6, 64.517 s | 81 / 6, 44.844 s |
| All 87, sequential | 78 / 9, 92.737 s | 81 / 6, 74.611 s |

The initial instrumented attempt failed at the probe barrier for both cases in normal and sequential runs (26.966 s and 21.847 s). The corrected control passed 2/2 in each mode (26.598 s and 18.066 s) and separately reproduced the byte transition in all four controlled observations. The role witness reached the expected receipt assertion after verifying the persisted role/revision and audit actor (10.799 s, exit 1).

Each target journal identity passed all five unforced executions in the resumed baseline and all six executions after the tracked fixture change. The older 79/8 and 81/6 results remain historical. The recovered pre-change sequential run added three intermittent failures to the six common cases. `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "LOCK", scenario: 0)` differed at byte 62. `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "RESTART", scenario: 1)` and `ConnectedAgent_CommandRunsRealSignalRHandlerAndPersistsOutcome(commandType: "SLEEP", scenario: 2)` reached a Windows journal sharing error on directory teardown. Their two leftover encrypted files were captured and inspected after process exit before deleting the test directories. Neither original target failed naturally in this recovered baseline, so their deterministic reproductions supply the causal evidence.

The new parallel and sequential TRX each match all 87 historical identities exactly. Both report 81 passed, 6 failed, 0 skipped. The union has six failures, all common, and 81 cases passed in both modes. All 22 ConnectedAgent, six observed-lock and 16 PostgreSQL cases passed in each post-correction run. The result verifies the tracked synchronization without declaring previous intermittent failures permanently resolved.

| Exact failing identity | Diagnostic in both final modes |
|---|---|
| `DeviceFlowHttpTests.AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "FAILED", error: "Agent execution failed")` | HTTP 404 for duplicate receipt (DeviceFlowHttpTests.cs:602) |
| `DeviceFlowHttpTests.AgentReceipt_IsDurableAndIdempotentAcrossReconnectWithoutCompletingCommand(status: "SUCCEEDED", error: null)` | HTTP 404 for duplicate receipt (DeviceFlowHttpTests.cs:602) |
| `DeviceFlowHttpTests.CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: False)` | Expected HTTP 404, received 200 (DeviceFlowHttpTests.cs:658) |
| `DeviceFlowHttpTests.CommandDeadline_ExpiresWithoutAcceptingLateSuccess(received: True)` | Timed out waiting for EXPIRED (DeviceFlowHttpTests.cs:666) |
| `DeviceFlowHttpTests.Task25_FailingCommandEndToEndAcceptance_AgentExecutorJournalToPostgresAndDistinctTerminalStatuses` | Expected ACKNOWLEDGED, received DISPATCHED (DeviceFlowHttpTests.cs:1165) |
| `DeviceFlowHttpTests.Tasks11To20_EnforcesRoleMatrixErrorsPowerSessionIsolationAndK03R01Lifecycle` | Expected ACKNOWLEDGED, received DISPATCHED (DeviceFlowHttpTests.cs:1078) |

The 65437, 65159, 54209 and 58975 disposable servers stopped and `pg_isready` returned exit 2 for each port. Their verified data directories, copied binaries and synthetic scratch were removed. Complete TRX, runner logs, schema witnesses and build logs remain in `%TEMP%/gcms-k04-journal-baseline-7aa50ed58088`, `%TEMP%/gcms-k04-journal-probe-8d7904b167e6`, `%TEMP%/gcms-k04-journal-control-bb2e4d740fbc`, `%TEMP%/gcms-k04-journal-fixed-e9ef65eb2bbc` and `%TEMP%/gcms-k04-journal-check-d29397335fbe`. Final full-mode TRX SHA-256 values are `59CB2793CA8C65386BCD86D494FA0BB7C87D8C411FD4858F925D94F7677D5FFC` for parallel and `A4F316AA013C2C369DC3E73265AEC3425EB38A2B42417380435200D19302C42D` for sequential. No physical device, primary or shared database, or deployment was involved.

### Git checkpoint and cleanup

The integration branch remains `integration/Dev-kar-K04-Phase4C-baseline`, with `HEAD=0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `MERGE_HEAD=8ac892e32aa8c941824bd8633238fc5b90c37087`. The exact 150 automatically staged path/status pairs and index SHA-256 `5DAED14BB669D91BFC1BFD479F6B378C3BBC5F833D5709041AB13C5D632F2818` matched the checkpoint. The two unmerged files still have stages 1, 2 and 3. The complete manual worktree inventory is:

```text
 M Documentation/Verification/Task_1103_K04_Security_Verification.md
MM Tests/BackendTests/BusinessModulesTests.cs
MM Tests/IntegrationTests/AdminSessionSnapshotTests.cs
MM Tests/IntegrationTests/DeviceFlowHttpTests.cs
AM Tests/IntegrationTests/InMemoryDevModeAuthTests.cs
MM Tests/IntegrationTests/ObservedLockRecoveryTests.cs
UU Tests/IntegrationTests/PackagedMigrationTests.cs
MM Tests/IntegrationTests/PostgreSqlIntegrationTests.cs
UU Tests/IntegrationTests/StationMigrationTests.cs
MM backend/GamingCafeApi/Services/BillingService.cs
MM backend/GamingCafeApi/Services/Services.cs
MM client/GamingCafeClientShared/DTOs/SharedDtos.cs
```

The marker scan of the manual paths and `git diff --check` were clear. The repository had no new untracked paths. Original Dev-kar was clean at the protected SHA. Its raw index SHA-256 was `7D4CA7D20205B8777BFCB7691D16C6422D2A8DD6724D6A1140E2B38E57105CA1` and report SHA-256 was `3CA1397E10EED409DABC02D2592410A572A652CC6679DB9279FA275D10C5D80B`. Backup refs resolved to `0b97940aff7ffa0e8b506b01db9c579d23e4e517` for `backup/Dev-kar-K04-Phase4B-20261209` and `9066f3cee59feba29bf5ee0de2d14b1a8f65e9ec` for `backup/Dev-kar-before-merge`. There was no fetch, staging, commit, push or merge restart. Phase 4C remains outside this checkpoint.

## Final consolidated implementation and acceptance checkpoint — 2026-12-09

### Authority and independently completed work

The final brief authorizes proceeding when the applicable owner decisions are documented. The retained decision matrix and local approval records still leave decisions A–I open. The only independently executable work in this checkpoint was the disposable harness warning correction, evidence verification and Git protection review. All tracked fixture and production changes from the preceding checkpoints were preserved. The documented 22-path scope remains the candidate inventory, with `backend/GamingCafeApi/Controllers/SessionsController.cs` conditional. No production, test source or tracked project reference changed during this checkpoint.

### MSB3246 root cause and verification

The original temporary harness emitted the following warning from SDK `Microsoft.Common.CurrentVersion.targets(2453,5)` in `ResolveAssemblyReferences`.

```text
warning MSB3246: Resolved file has a bad image, no metadata, or is otherwise inaccessible. PE image does not have metadata. PE image does not have metadata.
```

A fresh disposable copy of the same linked `GamingCafe.IntegrationTests.csproj` reproduced one warning and zero compile errors on clean, incremental and rebuild invocations. The diagnostic assembly-resolution logs identify primary reference `testhost` immediately before the warning and record its resolved path as `%USERPROFILE%/.nuget/packages/microsoft.testplatform.testhost/17.14.0/build/net8.0/x64/testhost.exe` at `{CandidateAssemblyFiles}`. The linked project had a redundant explicit compiler `Reference Include="testhost"` with a DLL hint from the retained output. MSBuild selected the native launcher through its candidate search path. Metadata inspection returned the same “PE image does not have metadata” for that executable. The corresponding NuGet runtime DLL has managed identity `testhost, Version=15.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a`.

The disposable project now omits the explicit compiler reference. It keeps its package-supplied test runner assets and the ProtectedData 10.0.0 alignment. After that sole edit, `dotnet build <harness> -c Release --no-restore --nologo -v:q -t:Rebuild` and the corresponding `-t:Build` both exited 0 with zero warnings and errors in 4.77 s and 2.77 s. The built managed assembly has no `testhost` compiler dependency. Both runtime files were present and matched their NuGet input hashes. `testhost.dll` SHA-256 `954D558D5F4E922186CA17CD68D6F49E83C66457C26FE5F73DBD387E20A60C50`; `testhost.exe` SHA-256 `A1C4F329DF0CB3D9B0E0754A1FCF4E8B778DF3038B2E3CE875BB23D5F8F5290D`.

`dotnet vstest <harness-output>/GamingCafe.IntegrationTests.dll /ListTests` exited 0 and discovered 90 cases. The 87 Agent identifiers exactly matched the retained execution TRX, and the other three were the deadline settlement cases. The launcher stays available at runtime. The warning was a disposable compile-time reference issue, distinct from the earlier ProtectedData conflict. Both recorded stock solution builds had zero warnings. This checkpoint ran discovery without a database operation. The disposable harness project, build logs, binlogs and discovery log remain in `%TEMP%/gcms-k04-msb3246-869e3da2098b`. Build output and intermediates were removed.

### Decisions needed to implement the remaining corrections

| Decision | Owner and exact decision required |
|---|---|
| A. Ordinary receipt | K03, R01 and A02 must confirm the terminal-result-only behavior or specify which command types accept an authenticated intermediate receipt and how it binds to the dispatch attempt. |
| B. Late result | K03 and R01 must define when a result received after expiry may be accepted, including the evidence required for any reconciliation. |
| C. Settlement boundary | K03 with Database and R01 review must confirm first-commit-wins or explicitly approve a strict cutoff and its transaction boundary. |
| D. Historical ACKNOWLEDGED | K03 and Database must decide which legacy ordinary rows can settle, which terminal outcome and history/outbox transition apply, and whether compatibility requires recovery. |
| E. Hub rejection | K03, K02, R01 and security review must approve the application-level result disposition, the fallback behavior and how mixed client/server versions learn acceptance, idempotent replay or rejection. |
| F. Journal retention | K02, K03 and R01 must approve which outcomes remain replayable, how permanent rejection is retained or quarantined, and the bounded retry and reconnect rules. |
| G. Quote compatibility | Pricing, Session, Frontend and Shared DTO owners must verify supported clients and approve signed `QuoteReference` intake bound to persisted `QuoteId`, or explicitly approve a coordinated retirement. Preserve explicit `rateId` binding. |
| H. Historical migration | The Database Owner must explicitly approve adding only `SESSION_TRANSFERRED` to the existing CHECK in `Database/Scripts/09_pricing_snapshot_and_quotes.sql`, or separately approve the data-preserving release-artifact strategy. |
| I. Release preflight | Release and Database owners must approve the authoritative ordered 18-migration validation and resource integrity change in `Deployment/Scripts/ReleasePreflight.ps1` for the selected historical strategy. |

The exact implementation candidate paths and compatibility checks remain in the K03 matrix and the consolidated scope checkpoint. Existing inclusion of `Services.cs` is limited to its previously authorized compatibility work. The acceptance implementation, full regression and manual staging instructions remain contingent on the actual owner decisions and final verified manual inventory.

### Acceptance evidence carried forward

Both final Agent TRX files were reread and matched the reported SHA-256 fingerprints. Each contains 81 passed, 6 failed and 0 skipped of the same 87 cases. The two receipt variants return 404; the late-result test expects 404 and receives 200; the legacy deadline poll is canceled; Task 25 and the role-matrix RESTART receipt assertion read DISPATCHED instead of ACKNOWLEDGED. The exact identities, diagnostic source locations and runtime configuration remain in the preceding regression table. These results are retained execution evidence, separate from the present harness discovery.

The stock compile block remains the 13 `CS1061` diagnostics in `Tests/BackendTests/SessionPricingAndLifecycleTests.cs` and `Tests/IntegrationTests/SessionManagerHttpTests.cs`, for `QuoteReference`, `QuotedAtUtc` and `TaxPolicy` on `PriceCalculationResultDto`. The earlier fresh and pinned-upstream migrations reached 18 IDs. Protected-local upgrade retains the recorded `23514` failure pending the historical strategy. The existing preflight results and independent 18-ID artifact inventory carry forward. This checkpoint adds no post-correction migration run, corrected preflight, packaging acceptance or full integrated regression. The original 60-scenario count remains 50 passed, 3 failed, 5 blocked and 2 not run. No Jira acceptance or Phase 4C work was initiated.

### Git and manual review status

The integration branch remains `integration/Dev-kar-K04-Phase4C-baseline`, at `HEAD=0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `MERGE_HEAD=8ac892e32aa8c941824bd8633238fc5b90c37087`. The exact 150 automatically staged entries match the recorded ordered name/status list. The two unmerged files remain `Tests/IntegrationTests/PackagedMigrationTests.cs` and `Tests/IntegrationTests/StationMigrationTests.cs`, each at stages 1, 2 and 3. Index SHA-256 remains `5DAED14BB669D91BFC1BFD479F6B378C3BBC5F833D5709041AB13C5D632F2818`. The exact 12-path manual edit inventory in the preceding checkpoint matches the current worktree, including this append-only report. The conflict-marker scan and `git diff --check` were clear. No new untracked artifacts, staging, commit or push occurred.

Original `Dev-kar` is clean at the protected SHA. Its raw index SHA-256 is `7D4CA7D20205B8777BFCB7691D16C6422D2A8DD6724D6A1140E2B38E57105CA1` and its report SHA-256 is `3CA1397E10EED409DABC02D2592410A572A652CC6679DB9279FA275D10C5D80B`. Both backup refs match the preceding checkpoint. The merge remains open at the owner-decision gate. The proposed commit message is retained for the later manual review: `merge: integrate Development/review while preserving K04 security remediation`.

## Authorized implementation continuation checkpoint — 2026-12-09

Reviewed the continuation against the final implementation brief and the decision table above. The continuation supplied no new owner decision or explicit authorization for A–I. Ordinary receipt, late-result evidence, the settlement time boundary, historical ACKNOWLEDGED rows, Hub result disposition, bounded journal retention, supported-client signed quote compatibility, the historical CHECK amendment or alternate migration path, and complete release preflight validation remain pending with their recorded owners. The 22-path candidate list grants no new implementation scope.

The existing fix and acceptance evidence carries forward. The disposable harness still references ProtectedData 10.0.0 and Microsoft.NET.Test.Sdk 17.14.0 and has no redundant direct testhost reference. The retained parallel and sequential TRX SHA-256 fingerprints match the journal checkpoint. Each records 81 passed, 6 failed and 0 skipped of 87. The 13 quote diagnostics and protected-local migration failure still block acceptance. No builds, test runs or database operations were repeated for this authorization check. The 60-scenario matrix remains 50 passed, 3 failed, 5 blocked and 2 not run.

Reverified the pinned parents, the exact 150-entry staged inventory, the index fingerprint and the exact 12-path manual inventory at line 2136. Only PackagedMigrationTests.cs and StationMigrationTests.cs remain unmerged, each with stages 1, 2 and 3. There were zero untracked files and zero conflict-marker matches on manual paths. The original Dev-kar worktree was clean and its HEAD, raw index, report and both backup refs matched their protected values. No source, dependency, index or ref change was made. Final staging commands depend on the approved implementation and the final verified manual inventory.


## Consolidated A–I implementation continuation — 2026-12-09

### Authority and changes

The supplied “Consolidated Technical Approval A–I and Final Integration Implementation” approves local implementation for the established scope under delegated development authority. The branch and both pinned parents were verified before editing. The approval explicitly leaves the historical migration amendment subject to the Database Owner. No separate Database Owner approval or unconditional release-artifact alternative was supplied. No new authority was inferred from a prior verification checkpoint.

| Decision | Local implementation and acceptance state |
|---|---|
| A — ordinary receipts | Authenticated ordinary dispatches can persist an intermediate `ACKNOWLEDGED` status with an Agent receipt log and no completion time or result. The dispatched command ID remains the attempt key for ordinary commands. Exact receipt replay is idempotent. WAKE and completion-lock keep their distinct paths. Disruptive command reservation continues while acknowledged. |
| B/C — result and settlement | The transaction that first commits a terminal outcome wins. Ordinary results remain eligible after the wall-clock deadline until settlement commits. The receipt, settlement and late-result assertions now explicitly arrange and verify the order. Concurrent settlement, result-first, sweep-first, duplicate and rollback evidence remains in the deadline tests. |
| D — legacy rows | An applicable incomplete legacy acknowledgement may be settled as an unconfirmed attempted outcome. A completed historical acknowledgement stays closed. Completion-lock correlation, current evidence and observed-lock replay protections remain. |
| E/F — RPC and journal | The existing RPC now returns whether the result was accepted or was a legitimate replay. The current Agent checks application acceptance, retries transport failures through the existing bounded path, and retains permanently rejected results in the encrypted journal outside pending replay. Local receipt never finalizes an execution result. Acceptance and idempotent replay share the positive wire value, and stale/invalid/permanent rejection share the negative value. Older Agents that ignore the result cannot distinguish those application outcomes. The full five-way response and old-Agent rejection behavior remain open. |
| G — quote | Reconciled the DTO, quote/session services and the two existing UI flows. The signed versioned reference resolves a persisted QuoteId. HMAC, rate, expiry, request and customer checks apply, alongside device proof for device-scoped quotes. The authoritative stored snapshot is used at start. Both IDs must agree when supplied together. Restricted hosted pricing retains its existing read boundary. Legacy, stateless GCMS-Q references lack a persisted identifier and require a fresh quote. The stock compile gate is resolved. |
| H — historical CHECK | The required Database Owner decision is explicit authorization to admit `SESSION_TRANSFERRED` in `Database/Scripts/09_pricing_snapshot_and_quotes.sql` while preserving the migration identifier. If historical editing is prohibited, Database Owner authorization of a specific data-preserving release-artifact alternative is required. The staged historical resource is byte-identical to pinned upstream. |
| I — preflight | Exact ordered migration identifiers, history entries, complete final transaction, pricing DDL and embedded/package SQL parity are verified by the offline validator. The expected inventory is independent of the artifact under test. |

No tracked project dependency changed for the disposable MSB3277 or MSB3246 corrections. The prior audit actor, observed-lock DTO, journal ordering and Task 25 asynchronous teardown changes remain. DeviceFlow now waits for the final server status and the durable journal result when asserting terminal behavior. The quote workflow now explicitly seeds the inclusive tax policy for independent execution. Pricing now selects the named active rate. The existing same-time event history read uses an ID tie-break. The standalone integration billing fixture creates an actual persisted STAFF identity for the negative authorization assertion.

### Manual inventory and review command

The following exact pathspec list describes all current manual worktree changes including the two source-reconciled but unmerged index entries and this report. The command is for manual review after acceptance. It was never executed by this continuation.



```powershell
git -C 'C:/Users/Personal/Desktop/project/gaming/GCMS-K04-Integration' add -- `
  'backend/GamingCafeApi/BackgroundServices/CommandLifecycleBackgroundService.cs' `
  'backend/GamingCafeApi/Controllers/SessionsController.cs' `
  'backend/GamingCafeApi/Hubs/AgentHub.cs' `
  'backend/GamingCafeApi/Repositories/Repositories.cs' `
  'backend/GamingCafeApi/Services/BillingService.cs' `
  'backend/GamingCafeApi/Services/Services.cs' `
  'client/GamingCafeClientAgent/Agent/AgentWorkerService.cs' `
  'client/GamingCafeClientAgent/Commands/CommandJournal.cs' `
  'client/GamingCafeClientShared/Contracts/SignalRContracts.cs' `
  'client/GamingCafeClientShared/DTOs/SharedDtos.cs' `
  'Deployment/Scripts/ReleasePreflight.ps1' `
  'Documentation/Verification/Task_1103_K04_Security_Verification.md' `
  'frontend/GamingCafeAdmin/AdminDashboard/src/features/sessions/components/StartForm.tsx' `
  'frontend/GamingCafeAdmin/src/pages/SessionsPage.tsx' `
  'frontend/GamingCafeAdmin/src/services/session-billing-api.ts' `
  'frontend/GamingCafeAdmin/src/types/index.ts' `
  'Tests/BackendTests/BusinessModulesTests.cs' `
  'Tests/BackendTests/SessionPricingAndLifecycleTests.cs' `
  'Tests/IntegrationTests/AdminSessionSnapshotTests.cs' `
  'Tests/IntegrationTests/DeviceFlowHttpTests.cs' `
  'Tests/IntegrationTests/InMemoryDevModeAuthTests.cs' `
  'Tests/IntegrationTests/ObservedLockRecoveryTests.cs' `
  'Tests/IntegrationTests/PackagedMigrationTests.cs' `
  'Tests/IntegrationTests/PostgreSqlIntegrationTests.cs' `
  'Tests/IntegrationTests/SessionManagerHttpTests.cs' `
  'Tests/IntegrationTests/StationMigrationTests.cs'
```

The automatic upstream inventory is the existing 150-path list at line 1537, reproduced by `git diff --cached --name-status --diff-filter=ACDMRT`. The two held merge entries remain `Tests/IntegrationTests/PackagedMigrationTests.cs` and `Tests/IntegrationTests/StationMigrationTests.cs`. They are included in the prospective manual list. The proposed commit message is `merge: integrate Development/review while preserving K04 security remediation`.

Protected merge parents are `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `8ac892e32aa8c941824bd8633238fc5b90c37087`. The integration index SHA-256 remains `5DAED14BB669D91BFC1BFD479F6B378C3BBC5F833D5709041AB13C5D632F2818`. The original Dev-kar worktree remains out of scope for edits.


### Compilation and runtime evidence

Stock solution Debug and Release and individual API, shared contracts and Agent builds all exited 0 with zero warnings and zero errors. The final full solution runs took 106.95 seconds Debug and 137.54 seconds Release. Individual runs took 14.25/11.82 seconds for API, 9.71/10.06 seconds for shared contracts and 5.37/7.76 seconds for Agent, in Debug/Release order. All 13 remaining quote compiler diagnostics are resolved. The prior 33 API errors, CS0102, CS0535, Agent CS0103, MSB3277 and MSB3246 did not recur. Build logs are in the disposable `gcms-k04-approved-b2f7f7d1b675` directory.

Offline frontend dependency installation, TypeScript checking and the production build exited 0. Vitest passed all 225 tests across 23 files. The production build emitted a bundle-size advisory. Logs are in `gcms-k04-front-23a96abb739f`. The secondary UI has no independent package manifest.

| Run | Passed | Failed | Skipped | Total | Exit | TRX SHA-256 |
|---|---:|---:|---:|---:|---:|---|
| Stock integration, parallel | 181 | 14 | 0 | 195 | 1 | `1572B1E633E196209A8ABFCED23A2BA333D6020594823036E3E66387D5EC75F2` |
| Stock integration, sequential | 182 | 13 | 0 | 195 | 1 | `2A03CEC61C6931E166891385FFD02F5F7EC5075222C3DC3F3F436293160FAF6B` |
| Exact Agent inventory, parallel | 87 | 0 | 0 | 87 | 0 | `B6777E5B3408C2A973A89879701C09E5319F73B9D33B7590FFDAB1D71628D2D1` |
| Exact Agent inventory, sequential | 86 | 1 | 0 | 87 | 1 | `81B82890EB9AE0B575B4C9112A7A5BBF907C0440593C15CE69072F3CD83073BE` |
| Standalone backend, parallel | 230 | 0 | 0 | 230 | 0 | `2882A38F55FB1663281F63F844E62C31AF5C19203CCE52A1E97C55582F29BDB5` |
| Standalone backend, sequential | 230 | 0 | 0 | 230 | 0 | `7DBE1B887E0FCDA6A2C5D2A4F94A4A4ED8EB152D864BA6F8157966717DA284DA` |
| Standalone security, parallel | 16 | 0 | 0 | 16 | 0 | `9D2F790D4626AA250F73097ACB051E052CCF306995639601F8D9BA4DBAE82E4E` |
| Standalone security, sequential | 16 | 0 | 0 | 16 | 0 | `AFB2E9A01B0D4796287E738ECFDCE3E46D743700431886099A4C5BC047ED8C4A` |
| Standalone Agent, parallel | 92 | 2 | 0 | 94 | 1 | `3F3717058FD48C350ADB61E82FA324207F75877755AE7D3A37A01716BC0D1A6A` |
| Standalone Agent, sequential | 93 | 1 | 0 | 94 | 1 | `E74F3905ABF342924B86793D470C44F9C8E0F26351F7B66E1F7A7F17AF70720C` |
| Command and quote focus before final fixture correction | 9 | 1 | 0 | 10 | 1 | `6E50A535720650263F3DEDF11815DC18AC8CAEE5EF1B6E875B0C7B7B645FE5A6` |
| Corrected quote, session and invoice HTTP flow | 1 | 0 | 0 | 1 | 0 | `A0ECBAA2C71D9408C2889E9CFAE0A856C7D301F86929F16B433C124CC4B37312` |
| Stock Agent contract with its declared seed | 3 | 0 | 0 | 3 | 0 | `A4CFE12B0AB0C4FE9418E155833C7E701E738F1C70E92EB38641C5EA901E047B` |

The full runs preceded the final quote-fixture tax setup. The new fixture passed in its own wired HTTP test on a fresh database. The stock full parallel run had 86 of the original 87 Agent cases pass and the stock full sequential diagnostic had 87 of 87. The isolated 87-case runs used the final stock build. Both original receipt variants, both sweep-first deadline variants, Task 25, and the RESTART role-matrix case passed across the focused control and both modes of the full and exact Agent inventories. All three deadline outcome tests, the K01 heartbeat case, the configured human multi-host revocation cases and both migration fixture classes passed in both full modes. The earlier K01 timeout did not recur. The fixture settings dependency reproduced in the stock sequential and focused quote test, and the final fixture passed independently. The intermittent other Agent integration case failed at the destination-online check during the full parallel run and at the post-reconnect session-end hint timeout in the exact sequential run. The same identity passed in the other two modes. All journal, byte integrity, audit and teardown assertions stayed active.

The standalone Agent journal/companion test `CommandJournalWithCommandExecutor_ReportsLockSuccessOrFailureAndDeduplicatesReconnect` returned UNKNOWN where its fixture expected SUCCEEDED in both modes. The named-pipe startup/shutdown test timed out only in the parallel standalone run. Stock Agent contract with its required seed passed all three cases, recovering a full-run 401 caused by the missing seed prerequisite.

#### Complete stock integration failures

The rows below list every distinct failure identity across the two complete stock runs. Raw TRX evidence contains the full errors and stack traces. The M03 inventory compares a two-migration baseline with the integrated eighteen-migration graph and also raised schema/precision/index discrepancies. Other failures include missing synthetic actor/configuration data and database serialization contention. Those checks remain intact.

| Test | Parallel | Sequential |
|---|---|---|
| `AgentBackendContractE2ETests.Agent_EnrollsApprovesAuthenticatesHeartbeatsAndAcknowledgesCommands_OverHttpAndSignalR` | Failed | Failed |
| `M02FinalInvoiceTests.FinalizedInvoiceAndLines_AreImmutable_ForSqlEfAndSourceInvoiceAmounts` | Failed | Passed |
| `M03.M03ConcurrencyTests.ConcurrentCashPayments_HttpApi_DistinctAndReplayedKeys` | Failed | Failed |
| `M03.M03ConcurrencyTests.ConcurrentPaymentFailureRecords_SameIdempotencyKey_HttpApi_NoServerError_OneRow` | Failed | Failed |
| `M03.M03ConcurrencyTests.ConcurrentStartSession_SamePc_HttpApi_ExactlyOneActiveSession` | Failed | Failed |
| `M03.M03SchemaAndIntegrityTests.EfModel_MatchesMigratedSchema_TablesColumnsTypesNullabilityKeys` | Failed | Failed |
| `M03.M03SchemaAndIntegrityTests.FinancialConstraints_RejectInvalidAmounts_PrecisionIsTwoDecimals_AndLedgerIsImmutable` | Failed | Failed |
| `M03.M03SchemaAndIntegrityTests.ForeignKeys_EveryReferenceColumnIsConstrained_AndInvalidReferencesAreRejected` | Failed | Failed |
| `M03.M03SchemaAndIntegrityTests.Indexes_MatchApprovedErdIndexCatalog` | Failed | Failed |
| `M03.M03SchemaAndIntegrityTests.Migrations_AllApplied_InOrder_WithNothingPending` | Failed | Failed |
| `M03.M03TransactionRollbackTests.HttpStartSession_DatabaseFailure_Returns500WithCorrelationId_LogsIt_AndPersistsNothing` | Failed | Failed |
| `PostgreSqlIntegrationTests.RealSignalR_AgentReconcilesStaleEventsAndReplayedOrderingWithCurrentSession` | Failed | Passed |
| `PricingPostgreSqlIntegrationTests.Api_MissingTaxConfiguration_Returns409WithActionableBody_AndValidationEndpointReportsIt` | Failed | Failed |
| `PricingPostgreSqlIntegrationTests.PostgreSql_QuoteSnapshotDiscountAndExtension_PersistAndReconcile` | Failed | Failed |
| `SessionManagerHttpTests.PricingQuoteToSessionStartAndPartialThenFullCashInvoiceWorkflow_PersistsAndValidatesOverHttp` | Passed | Failed |

### Database paths and offline release preflight

All databases were synthetic and on independently initialized PostgreSQL 17.11 loopback clusters. The harness verified the actual data directory, database, owner, port and server version before use. EF upgrade connections used the expected-database and isolated-target guards.

| Path | Result | Witness |
|---|---|---|
| Fresh installation | Pass | Current ordinary emitted SQL applied all exact 18 IDs and created pricing, command, session, audit and security revision objects. |
| Pinned upstream | Pass | Exact 17 source IDs installed, guarded EF upgrade reached 18 and preserved the synthetic user. |
| Protected local | Fail, reproduced | Guarded EF update returned exit 1 and SQLSTATE `23514` on `session_events_event_type_check`. The same 15 IDs, one synthetic transfer event and security revision 2 survived. The pricing table remained absent, confirming transaction rollback. |

The emitted integrated SQL SHA-256 is `A3BF11E04A6F1251DE26CD99E096458F8ACA4EAF01659E343A8B3C6433D04667`. The independently loaded offline validator accepted the 18-migration release artifact and rejected missing, duplicate, unexpected, misordered, truncated and malformed pricing-DDL variants. The resource integrity probe matched packaged and embedded migration bytes and rejected a disposable altered pricing resource. Full packaging remains an integration gate.

Development Kestrel returned 200 for health, readiness, OpenAPI and Scalar and 401 for anonymous profile. Production Kestrel on isolated HTTPS returned 200 for health and readiness, 404 for OpenAPI and Scalar, and 401 for anonymous profile. Synthetic login and authenticated profile returned 200. The authenticated SignalR WebSocket handshake succeeded. PostgreSQL used VerifyFull, with TLS 1.3 witnessed by the disposable cluster. The test client used an application-scoped CA with no trust store change.

### Matrix and review disposition

The original sixty scenario identities and statuses remain 50 passed, 3 failed, 5 blocked and 2 not run. The transport and regression evidence did not clear the open acceptance scenarios, including K04-060. The remaining failed scenarios are K04-009, K04-050 and K04-060. The blocked scenarios are K04-010, K04-014–016 and K04-056. The two scenarios not run are K04-039 and K04-051.

The Database Owner decision remains outstanding for the exact historical CHECK amendment described above. The full stock integration suite, standalone Agent unit inventory, intermittent SignalR replay and the complete E/F wire distinctions remain open. The new signed quote protocol requires refresh of any old stateless token. No approval for a coordinated retirement was inferred. The integration baseline is held for review with all automatic index entries preserved. Jira 1103 remains open and Phase 4C has not started.

The protected Dev-kar worktree remained clean at `0b97940aff7ffa0e8b506b01db9c579d23e4e517`. Its index SHA-256 was `7D4CA7D20205B8777BFCB7691D16C6422D2A8DD6724D6A1140E2B38E57105CA1` and its report SHA-256 was `3CA1397E10EED409DABC02D2592410A572A652CC6679DB9279FA275D10C5D80B`. Backup refs `backup/Dev-kar-K04-Phase4B-20261209` and `backup/Dev-kar-before-merge` remained at `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `9066f3cee59feba29bf5ee0de2d14b1a8f65e9ec`. The 150 automatic paths and both unmerged entries remain in the unchanged integration index. There are 26 distinct manual worktree paths and no untracked repository artifacts. No staging, commit, push, deployment or physical command occurred.

Evidence retained in disposable directories under the local temp folder includes complete TRX files and logs in `gcms-k04-final-acceptance-5fb766ace682`, `gcms-k04-agent-inventory-474b88527254`, `gcms-k04-approved-final-912c3a7052bf`, `gcms-k04-quote-control-aaa5cf1dc934`, `gcms-k04-protected-control-7a692bf88b7d`, `gcms-k04-preflight-93b33c63ce56` and `gcms-k04-production-smoke-d7fdf276d1de`. PostgreSQL runners stop their private instances, check that the matching port is unresponsive and remove the verified cluster data directories. The Production probe removed its temporary keys and certificates.


## End-of-day development checkpoint — 9 December 2026

The user approved the completed technical implementation and its successful verification as the current local development checkpoint. Final integration acceptance, Database Owner authorization, Project Head approval and production release authorization remain pending. Jira Task 1103 remains In Progress.

### Accepted completion and verification

- All 13 quote compilation errors were resolved. The stock solution, API, Shared and Agent Debug and Release builds passed with zero warnings and errors.
- Frontend type checking and the production build passed. All 225 frontend tests passed. Backend passed 230/230 and security passed 16/16 in both parallel and sequential modes.
- All six previously failing Agent cases passed. The previous Phase 4A, Phase 4B and Phase 4B.1 security corrections remain in the integration worktree.
- Fresh PostgreSQL installation reached 18 migrations and the pinned upstream upgrade reached 18 from 17. The offline release preflight accepted the complete ordered 18-migration artifact, rejected all six malformed variants and rejected the resource-integrity mutation.
- Development OpenAPI and Scalar, Production HTTPS and authenticated WSS, and `git diff --check` passed. The verification inventories and retained TRX fingerprints are recorded at line 2273.

| Regression inventory | Parallel | Sequential | Outstanding evidence |
|---|---:|---:|---|
| Full PostgreSQL integration | 181/195 passed | 182/195 passed | The final quote fixture correction passed independently on a fresh database. The complete post-correction inventory remains pending. |
| Exact 87-case Agent inventory | 87/87 passed | 86/87 passed | One intermittent SignalR session replay timeout in the sequential run. |
| Standalone Agent | 92/94 passed | 93/94 passed | The lock/journal test failed in both modes. The named-pipe startup/shutdown timeout occurred only in parallel. |

The original 60-scenario K04 matrix remains **50 passed, 3 failed, 5 blocked and 2 not run (83.33%)**.

### Blockers and compatibility decisions

- Protected-local PostgreSQL migration path C reproduced SQLSTATE `23514` and rolled back. The 15 historical migration IDs, synthetic transfer event and security revision 2 survived. The exact owner decision still required is Database Owner authorization to admit `SESSION_TRANSFERRED` to the existing event-type CHECK in `Database/Scripts/09_pricing_snapshot_and_quotes.sql` while preserving its migration identifier, or authorization for a specific data-preserving alternative.
- The Agent RPC groups accepted results with legitimate idempotent replays and groups application rejections. Older Agents that ignore the response cannot distinguish application rejection. Existing stateless signed quote references require a fresh quote. Whether these behaviors meet supported-client contracts remains open.
- Full PostgreSQL and Agent regression, final acceptance and manual integration commit review remain open.

### Protected integration state

The integration worktree is `C:/Users/Personal/Desktop/project/gaming/GCMS-K04-Integration` on `integration/Dev-kar-K04-Phase4C-baseline`. HEAD is `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and MERGE_HEAD is `8ac892e32aa8c941824bd8633238fc5b90c37087`. The integration index SHA-256 remains `5DAED14BB669D91BFC1BFD479F6B378C3BBC5F833D5709041AB13C5D632F2818`. The 150 automatic paths at line 1537 and the 26 distinct manual paths and review command at line 2232 remain current. The index still contains the two unmerged entries for `Tests/IntegrationTests/PackagedMigrationTests.cs` and `Tests/IntegrationTests/StationMigrationTests.cs`. There are no untracked repository files.

Original `Dev-kar` is clean at the protected HEAD. Its index SHA-256 is `7D4CA7D20205B8777BFCB7691D16C6422D2A8DD6724D6A1140E2B38E57105CA1` and its verification report SHA-256 is `3CA1397E10EED409DABC02D2592410A572A652CC6679DB9279FA275D10C5D80B`. `backup/Dev-kar-K04-Phase4B-20261209` remains at `0b97940aff7ffa0e8b506b01db9c579d23e4e517` and `backup/Dev-kar-before-merge` remains at `9066f3cee59feba29bf5ee0de2d14b1a8f65e9ec`. The retained PostgreSQL and Agent TRX counts and fingerprints were checked by reading the files. The report append was the sole write for this checkpoint.

### Execution sequence for 10 December 2026

Resume only after the user explicitly requests continuation.

1. Obtain applicable Database Owner authorization before amending the historical event CHECK or applying a specific data-preserving alternative. Preserve existing records, relationships, timestamps, revisions, event types and migration history. Verify fresh installation, pinned upstream upgrade and protected-local upgrade using independent disposable databases.
2. Read the retained PostgreSQL TRX files and investigate the unique failures in both modes. Identify fixture, production, historical and intermittent failures, preserve the final quote fixture fix, apply authorized corrections and rerun the complete inventory in both modes with all assertions active.
3. Investigate the SignalR replay timeout, standalone lock/journal failure and any mode-specific failures. Preserve journal synchronization and teardown. Use deterministic synchronization and rerun the 87-case and 94-case Agent inventories in both modes.
4. Review the Agent RPC and signed-quote behaviors against supported-client requirements. Obtain applicable owner decisions for unresolved compatibility issues.
5. After approved corrections, rerun Debug and Release builds, backend, security, PostgreSQL, both Agent inventories, frontend, all three migration paths, offline positive and negative preflight, and Development and Production transport checks. Retain complete evidence and update K04 scenario statuses only from scenario-specific results.
6. Reconcile the manual inventory, return exact staging commands and obtain applicable review and acceptance before any manual commit. Proposed message is `merge: integrate Development/review while preserving K04 security remediation`.

Phase 4C begins after the integrated baseline is accepted. The remaining roadmap then continues through Phases 4D, 4E, 4F.1, 4F.2, 4F.3, 5 and 6. No additional implementation, test, migration, staging, commit, push or deployment occurred at this end-of-day checkpoint.
