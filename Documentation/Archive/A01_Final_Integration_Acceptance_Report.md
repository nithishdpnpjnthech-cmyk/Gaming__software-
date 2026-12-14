# A01 final integration verification and acceptance

**Date** 4 December 2026 (IST)  
**Branch** `Dev-amr` at `55efe6fa7dde6cdc8d459f038b922a0ed811736f`  
**Acceptance** Open. Automated verification found one failure in the in-memory concurrency test. PostgreSQL audit atomicity and authenticated Floor acceptance remain blocked.

## Git and completed work

The working tree was clean at the start, and `Dev-amr` was three commits ahead of `origin/Dev-amr`. The existing `stash@{0}` was preserved. Task 4 adds this report. There were no feature edits, staging actions, commits, or pushes.

| Task | Commit | Changed files |
| --- | --- | --- |
| 1 · Last Seen | `f0fcefc85ecea61cfc16590547447fe96cf703d6` · `fix: clarify pending device last-seen status` | [device-operations.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/features/device-operations.tsx), [Floor.test.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/features/floor/pages/Floor.test.tsx) |
| 2 · Hostname | `55efe6fa7dde6cdc8d459f038b922a0ed811736f` · `fix: preserve and validate pending device hostnames` | [Services.cs](backend/GamingCafeApi/Services/Services.cs), [DeviceRegistrationTests.cs](Tests/BackendTests/DeviceRegistrationTests.cs), [device-operations.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/features/device-operations.tsx), [Floor.test.tsx](frontend/GamingCafeAdmin/AdminDashboard/src/features/floor/pages/Floor.test.tsx) |
| 3 · Decision workflow inspection | No commit | No files changed. |
| 4 · Final verification | No commit | This report. |

## Requirements and results

| Check | Classification | Evidence |
| --- | --- | --- |
| Pending list and count | Source/Test Verified | `/floor` mounts the pending panel. Its table and the Device approval navigation badge share the pending query. The badge is the unfiltered total, and the table displays filtered, paginated rows as applicable. [Shell](frontend/GamingCafeAdmin/AdminDashboard/src/App.tsx#L391) · [Panel](frontend/GamingCafeAdmin/AdminDashboard/src/features/device-operations.tsx#L171) |
| Device identity and hostname | Source/Test Verified | The pending projection includes name, code, hostname and registration time. Registration preserves a known hostname when a retry omits it, and the Floor trims the display value. Unit and component suites passed. [Projection](backend/GamingCafeApi/Controllers/DeviceControllers.cs#L230) · [Registration tests](Tests/BackendTests/DeviceRegistrationTests.cs) |
| Last Seen | Source/Test Verified | The inventory-by-ID lookup differentiates loading, missing row, absent timestamp and request failure, and formats valid timestamps safely. Component tests passed. [Floor tests](frontend/GamingCafeAdmin/AdminDashboard/src/features/floor/pages/Floor.test.tsx#L88) |
| Approve and reject confirmations and duplicate clicks | Source/Test Verified | Both paths require confirmation. Tests exercise cancel, double-click protection, and one request with the captured revision. [Floor tests](frontend/GamingCafeAdmin/AdminDashboard/src/features/floor/pages/Floor.test.tsx#L138) |
| Roles and 401/403/404/409 handling | Source/Test Verified | STAFF can list and has no decision buttons. ADMIN and SUPER_ADMIN may decide. The component covers all four error responses. In the concurrent HTTP test, the authentication and STAFF permission assertions and the one-200/one-409 assertions completed before the audit assertion failed. The direct PostgreSQL-backed runtime check was limited to the unauthenticated GET. [Role rules](backend/GamingCafeApi/Controllers/DeviceControllers.cs#L230) · [HTTP test](Tests/IntegrationTests/DeviceFlowHttpTests.cs#L175) |
| Pending, inventory and Floor refresh after decisions | Source/Test Verified | Both decisions invalidate the three queries, and the component tests verify row removal after mocked responses. The integration notification tests exercise the post-save SignalR event and enrollment state. [Refresh](frontend/GamingCafeAdmin/AdminDashboard/src/services/device-operations.ts#L13) · [Live subscription](frontend/GamingCafeAdmin/AdminDashboard/src/services/live.ts#L37) |
| Atomic decision audit under concurrency | Failed | In the EF Core InMemory run, the competing requests returned one 200 and one 409, but both `DEVICE_APPROVED` and `DEVICE_REJECTED` audit rows were present where one was expected. Failure at [DeviceFlowHttpTests.cs:201](Tests/IntegrationTests/DeviceFlowHttpTests.cs#L201). PostgreSQL atomicity remains **Blocked**. InMemory does not provide PostgreSQL transaction semantics, so the result does not establish the PostgreSQL outcome. [Save path](backend/GamingCafeApi/Repositories/Repositories.cs#L137) |
| Existing local API health, readiness and anonymous pending GET | Passed | Direct read-only requests on port 5268 returned 200 Healthy with `databaseConnected=true`, 200 Ready and 401 with a Bearer challenge, respectively. |
| Authenticated Floor acceptance | Blocked | No approved isolated deployment running the reviewed revision, designated Windows PC or pending test enrollments, or authorized ADMIN, SUPER_ADMIN and STAFF sessions were available. No live registration, decision, authenticated refresh, or screenshot was captured. |
| J01/K01 confirmation | Blocked | Existing contracts and unsent review requests are in the [A01 reproduction report](A01_Pending_Device_Approval_Reproduction_Report.md). Explicit confirmation is outstanding. |

## Automated evidence

| Suite | Passed | Failed | Skipped | Exit |
| --- | ---: | ---: | ---: | ---: |
| Floor component, Vitest/jsdom | 22 | 0 | 0 | 0 |
| Service adapters, Node | 10 | 0 | 0 | 0 |
| Backend unit suite including registration and hostname | 53 | 0 | 0 | 0 |
| Focused registration and approval/rejection HTTP integration, EF Core InMemory | 8 | 1 | 0 | 1 |
| **Total** | **93** | **1** | **0** | |

Run the frontend commands from `frontend/GamingCafeAdmin`.

```powershell
npm.cmd test -- AdminDashboard/src/features/floor/pages/Floor.test.tsx
node --test tests/service-adapters.test.mjs
```

Run the backend commands from the repository root. The two invocations used separate temporary build directories and a local package source. The integration command selects existing `DeviceFlowHttpTests` for registration, approval, rejection, enrollment notification, roles and concurrency. The test server used EF Core InMemory with process-scoped settings. No PostgreSQL data or schema was changed by the test commands.

```powershell
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE='false'
$acceptanceArtifacts=Join-Path $env:TEMP ('gcms-acceptance-' + [guid]::NewGuid().ToString('N'))
dotnet test Tests/BackendTests/GamingCafe.Api.Tests.csproj --artifacts-path $acceptanceArtifacts -p:RestoreSources=D:/GamingCafe-Tooling/nuget-packages -p:NuGetAudit=false

$acceptanceArtifacts=Join-Path $env:TEMP ('gcms-acceptance-' + [guid]::NewGuid().ToString('N'))
$env:UseInMemoryDatabase='true'
$env:DOTNET_ENVIRONMENT='Development'
$env:ASPNETCORE_ENVIRONMENT='Development'
dotnet test Tests/IntegrationTests/GamingCafe.IntegrationTests.csproj --artifacts-path $acceptanceArtifacts -p:RestoreSources=D:/GamingCafe-Tooling/nuget-packages -p:NuGetAudit=false --filter 'FullyQualifiedName~DeviceFlowHttpTests.Register_RepeatedIdentityRemainsPending|FullyQualifiedName~DeviceFlowHttpTests.PendingList_ApprovalAndAudit|FullyQualifiedName~DeviceFlowHttpTests.EnrollmentNotification|FullyQualifiedName~DeviceFlowHttpTests.Reject_PreventsTokenIssue|FullyQualifiedName~DeviceFlowHttpTests.PendingReview_|FullyQualifiedName~DeviceFlowHttpTests.Resubmission_'
```

Integration failure transcript excerpt:

```text
PendingReview_RequiresAdminAndCommitsOnlyOneCompetingDecision [FAIL]
Assert.Single() Failure: The collection contained 2 items
Audit actions: DEVICE_REJECTED, DEVICE_APPROVED
DeviceFlowHttpTests.cs:line 201
Failed: 1, Passed: 8, Skipped: 0, Total: 9
```

## Live evidence and acceptance decision

At 16:59 IST, the existing Development API at `http://127.0.0.1:5268` reported healthy PostgreSQL connectivity and readiness. The unauthenticated pending GET returned the expected Bearer challenge. The process started at 10:49 IST and predates both task commits. These results establish the existing service baseline. They do not verify the current build in a browser.

Keep acceptance open. Re-run the concurrency scenario on an approved, already-provisioned isolated PostgreSQL environment to verify that the losing decision leaves no audit row. Then use an approved deployment of the reviewed commit, designated test enrollments and authorized operator sessions to capture redacted evidence for ADMIN approval, SUPER_ADMIN rejection, STAFF read-only and 403, and queue, inventory and Floor refresh. Use the designated Windows PC to verify hostname from registration through the Floor. Obtain J01/K01 confirmation for A01 closure. No feature changes were made after the integration failure.
