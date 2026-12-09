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
