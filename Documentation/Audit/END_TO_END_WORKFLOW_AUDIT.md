# End-to-End Workflow Audit

## Workflow 1: New PC Registration
```mermaid
sequenceDiagram
    participant Setup as GamingCafe.AgentSetup
    participant Agent as GamingCafe.ClientAgent
    participant API as GamingCafe.Api
    participant DB as PostgreSQL
    participant UI as GamingCafeAdmin
    Setup->>API: POST /api/devices/register (DisplayName, PublicKeyPem, Thumbprint)
    API->>DB: Insert devices (PENDING) + device_credentials (PENDING)
    UI->>API: POST /api/devices/approvals/{id}/approve
    API->>DB: Set APPROVED + ACTIVE
    Agent->>API: POST /api/auth/device/challenge & /login (X.509 RSA-2048)
    API-->>Agent: Device JWT
    Agent->>API: SignalR /hubs/agent Connect
```
- **Status:** **WORKING (Code & Automated Tests)**. `client/GamingCafeAgentSetup` (`MainViewModel.cs`) now supports `DisplayName` editing and exports `PublicKeyPem` + `PrivateKeyBase64`. **Gap:** `BackendDeviceId` is persisted in plaintext `agent_config.json`.

## Workflow 2: Start Gaming Session
- **Trace:** `SessionsPage.tsx` -> `POST /api/sessions/start` -> `GamingSessionService.StartSessionAsync` (DB transaction + partial unique index + invoice/payment) -> `AgentHub` sends `SessionStarted` -> `AgentWorkerService` broadcasts `UNLOCK` over `GamingCafe_IPC` -> `LockScreen` switches to compact top-right HUD.
- **Status:** **PARTIALLY VERIFIED**. Backend + DB + IPC unit tests pass; physical Windows 11 LockScreen unlock + fullscreen game behavior is **NOT VERIFIED**.

## Workflow 3: Session Extension
- **Trace:** `LockScreen` (`+30m` button) -> `EXTENSION_REQUEST` over `GamingCafe_IPC` -> `AgentWorkerService.OnExtensionRequested` (`async void`!) -> `AgentHub.RequestSessionExtension` -> `AdminDashboard` SignalR `ExtensionRequestReceived` -> `SessionsPage.tsx` (polls every 4s instead of SignalR!) -> `POST /api/sessions/extension-requests/{id}/review` -> `SessionUpdated` -> `TIMESYNC` IPC.
- **Status:** **PARTIALLY COMPLETED**. Gaps: `async void` crash risk in `AgentWorkerService`, 4s polling in `SessionsPage.tsx`, no price display on LockScreen extension UI.

## Workflow 4: Session Expiry
- **Trace:** `SessionTimerBackgroundService` detects expiry -> marks `EXPIRED` -> `AgentHub` sends `SessionExpired` -> `AgentWorkerService` broadcasts `LOCK` -> `LockScreen` shows fullscreen `EXPIRED` overlay.
- **Status:** **IMPLEMENTED – NOT VERIFIED ON PHYSICAL PC**.

## Workflow 5: Food Ordering
- **Trace:** No backend controllers, no database tables, no Agent/LockScreen UI, and no connected Admin UI exist.
- **Status:** **NOT IMPLEMENTED**.

## Workflow 6: Device Disconnection
- **Trace:** SignalR disconnect -> `AgentHub.OnDisconnectedAsync` logs `DISCONNECTED` & notifies `AdminDashboard` (`DeviceDisconnected`) -> `DeviceTimeoutBackgroundService` marks `TIMEOUT` after `heartbeat_timeout_seconds` (default 15s) -> `AgentWorkerService` `WithAutomaticReconnect` / outer loop reconnects.
- **Status:** **PARTIALLY VERIFIED** (verified in unit/integration tests; `backend/GamingCafeApi` lacks heartbeat sequence/ACK tracking).
