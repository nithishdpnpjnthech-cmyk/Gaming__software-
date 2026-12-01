# Phase 22: GamingCafe Lock Screen Companion — Architecture

## 1. High-Level Topology

```mermaid
flowchart LR
    API["GamingCafe.Api (SignalR Hub)"] <-->|"SignalR / HTTPS/WSS"| Agent["GamingCafe.ClientAgent (Session 0 Service, LocalSystem)"]
    Agent -->|"WTSQueryUserToken + CreateProcessAsUser"| UI["GamingCafe.LockScreen.exe (Interactive Console Session 1+)"]
    Agent <-->|"Named Pipe: GamingCafe_IPC (NDJSON, max 16 KB/line)"| UI
```

## 2. Process & Session Isolation

| Component | Windows Session | Identity / Privilege | Responsibility |
| :--- | :--- | :--- | :--- |
| `GamingCafe.ClientAgent.exe` | Session 0 (Windows Service) | `LocalSystem` | SignalR communication with `GamingCafe.Api`, local `GamingCafe_IPC` pipe server, command execution (`LOCK`, `UNLOCK`, `PAUSE`, `RESUME`, `TIMESYNC`), and 5s interactive session watchdog. |
| `GamingCafe.LockScreen.exe` | Session 1+ (Active Console User) | Interactive logged-in user token | Fullscreen WPF overlay (`LOCKED`, `PAUSED`, `EXPIRED`), compact top-right HUD (`ACTIVE`), 1-second local countdown timer, `+30m` extension requests, and Windows-Admin recovery (`Ctrl+Shift+Alt+F12`). |

### Why Separate Processes?
Windows Vista+ enforces **Session 0 Isolation**: services running in Session 0 cannot render interactive WPF windows on the user's desktop. `InteractiveSessionLauncher` bridges Session 0 to the active physical console session (`WTSGetActiveConsoleSessionId`) using supported Win32 APIs (`WTSQueryUserToken`, `DuplicateTokenEx`, `CreateEnvironmentBlock`, `CreateProcessAsUser`).

---

## 3. Named Pipe IPC Contract (`GamingCafe_IPC`)

Uses existing DTOs from `client/GamingCafeClientShared/DTOs/IpcDtos.cs`:
- `LockScreenIpcMessage` (`MessageType`, `PayloadJson`, `TimestampUtc`)
- `LockScreenTimeSyncPayload` (`SessionId`, `CustomerName`, `RemainingSeconds`, `AllocatedDurationMinutes`, `SessionStatus`)

### Supported `MessageType` Values
- **Server -> Companion**: `LOCK`, `UNLOCK`, `PAUSE`, `RESUME`, `TIMESYNC`
- **Companion -> Server**: `EXTENSION_REQUEST` (with requested minutes clamped server-side to `[1, 480]`)

### Pipe Hardening & Resilience
- **Pipe ACLs**: Configured for `LocalSystem`, `BuiltIn\Administrators`, and `InteractiveUsers` (`PipeSecurity`).
- **Bounded Reads**: Both `LockScreenIpcServer` and `LockScreenIpcClient` cap incoming lines at `16 * 1024` bytes (`16 KB`) to prevent memory exhaustion.
- **State Replay on Reconnect**: `LockScreenIpcServer` caches `_lastStateMessage` and immediately replays it whenever `GamingCafe.LockScreen.exe` connects or reconnects after a crash/restart.
- **Client Backoff**: `LockScreenIpcClient` reconnects automatically with `1s -> 5s` backoff.

---

## 4. UI State Machine (`LockScreenStateMachine`)

| `CompanionUiState` | Triggered By (`MessageType`) | Visual Mode | User Interaction |
| :--- | :--- | :--- | :--- |
| `Locked` | `LOCK` (or default startup state) | Fullscreen topmost overlay | Blocks desktop interaction; shows PC name, cafe branding, connection status. |
| `Active` | `UNLOCK` / `RESUME` / `TIMESYNC` (`Active`) | Compact top-right non-blocking HUD | Displays customer name, live `HH:MM:SS` countdown, and `+30m` extension button. |
| `Paused` | `PAUSE` / `TIMESYNC` (`Paused`) | Fullscreen topmost overlay | Freezes countdown and shows paused session notice. |
| `Expired` | `TIMESYNC` (`Expired`) or local countdown reaching `00:00:00` | Fullscreen topmost overlay | Displays expiry notice and `+30m` extension request button. |
