# GCMS Phase 21 — Windows LockScreen Companion & IPC Security Architecture

## 1. Executive Summary & Security Boundary Analysis

In a commercial gaming cafe environment, customer workstations operate in an untrusted, adversarial setting. Customers may attempt to bypass time limits, terminate background services, open unauthorized task managers, or use key combinations to exit kiosk modes.

### 1.1 The Low-Level Hook Fallacy (`WH_KEYBOARD_LL`)
A common misconception in Windows software development is treating the Win32 API `SetWindowsHookEx(WH_KEYBOARD_LL, ...)` as a complete security sandbox.
- **Fundamental Architectural Limit**: Windows kernel and Winlogon explicitly reserve the **Secure Attention Sequence (SAS)** — `Ctrl + Alt + Del`. Windows **does NOT deliver `Ctrl + Alt + Del` to any user-mode hook**, regardless of integrity level or privileges.
- **Hook Removal / Process Suspension**: A standard user process can be suspended or targeted via tools like Process Hacker if permissions allow.
- **Therefore**: GCMS treats `WH_KEYBOARD_LL` as **one layer in a defense-in-depth model**, rather than the primary security boundary.

---

## 2. Layered Defense-in-Depth Architecture

```mermaid
graph TD
    subgraph Layer1["Layer 1: Windows OS & Group Policy Kiosk Enforcement"]
        L1A["DisableTaskMgr = 1 (Registry)"]
        L1B["DisableLockWorkstation = 1 (Registry)"]
        L1C["NoWinKeys = 1 (Explorer Policy)"]
        L1D["HideFastUserSwitching = 1 (System Policy)"]
    end

    subgraph Layer2["Layer 2: Session 0 Windows Service Watchdog"]
        L2A["GCMS Windows Service (SYSTEM)"]
        L2B["WTS Session Change Listener"]
        L2C["Process Monitor & 200ms Respawn Watchdog"]
        L2D["Named Pipe IPC Server with Strict DACL"]
    end

    subgraph Layer3["Layer 3: Session 1+ WPF LockScreen Companion"]
        L3A["WS_EX_TOPMOST Borderless Fullscreen Window"]
        L3B["WS_EX_TOOLWINDOW (Hidden from Alt+Tab)"]
        L3C["Low-Level Keyboard Hook (WH_KEYBOARD_LL)"]
        L3D["Named Pipe Client with Heartbeat Handshake"]
    end

    subgraph Layer4["Layer 4: Emergency Admin Maintenance & Recovery"]
        L4A["Ctrl + Alt + F12 Admin PIN Prompt"]
        L4B["180s Offline LAN Disconnect Fallback"]
        L4C["Safe-Mode & Maintenance Mode Rollback"]
    end

    Layer1 --> Layer2
    Layer2 --> Layer3
    Layer3 --> Layer4
```

### 2.1 Layer 1: Windows OS Registry Kiosk Policies
Applied automatically on client stations via GCMS installation policy (`HKLM\Software\Policies\Microsoft\Windows\System` and `HKCU\Software\Microsoft\Windows\CurrentVersion\Policies\System`):
- `DisableTaskMgr = 1`: Blocks opening Task Manager via `Ctrl+Shift+Esc`, right-click on taskbar, or `Ctrl+Alt+Del`.
- `DisableChangePassword = 1`: Prevents users from modifying the gaming user password.
- `DisableLockWorkstation = 1`: Suppresses the native Windows `LockWorkStation()` lock screen, ensuring the custom GCMS branded kiosk screen remains authoritative.
- `NoWinKeys = 1`: Disables Windows Key system shortcuts at the OS shell level.

### 2.2 Layer 2: Session 0 Windows Service Watchdog (`GamingCafe.ClientAgent`)
- Runs as `NT AUTHORITY\SYSTEM` in isolated Session 0.
- Listens to Terminal Services notifications (`WTSRegisterSessionNotification`). When a user logs in to the desktop (Session 1), the service calls `WTSQueryUserToken` and spawns `GamingCafe.LockScreen.exe` in that interactive session using `CreateProcessAsUser`.
- Tracks companion process PID. If the process is terminated (e.g. killed via command line), the service respawns it within **200 milliseconds**.

### 2.3 Layer 3: Interactive WPF Kiosk Companion (`GamingCafe.LockScreen`)
- Runs in Session 1 (the interactive user desktop context).
- Presents a hardware-accelerated WPF fullscreen window set to `WS_EX_TOPMOST` and `WS_EX_TOOLWINDOW`.
- Implements `WH_KEYBOARD_LL` intercepting:
  - Windows Keys (`VK_LWIN`, `VK_RWIN`)
  - Application Switching (`Alt + Tab`, `Alt + Esc`)
  - Start Menu Activation (`Ctrl + Esc`)
  - Direct Close Commands (`Alt + F4`)
- Connects to the Session 0 Service via authenticated Named Pipe.

---

## 3. Secure Local IPC via Named Pipes

Communication between the Session 0 Service and Session 1 LockScreen companion occurs strictly over Windows Named Pipes.

### 3.1 Pipe Naming & Security DACL
$$\text{Pipe Path} = \mathbf{\backslash\backslash.\backslash\text{pipe}\backslash\text{GamingCafe\_IPC\_}}\{\text{SessionId}\}$$

To prevent rogue local processes or low-privilege malware from spoofing commands or tampering with the lock screen:
- **Discretionary Access Control List (DACL)**:
  - `NT AUTHORITY\SYSTEM`: Full Control (`PipeAccessRights.FullControl`).
  - `BUILTIN\Administrators`: Full Control.
  - `NT AUTHORITY\INTERACTIVE` (Active Desktop User): Read / Write only (`PipeAccessRights.ReadWrite`).
  - `Everyone` / `Anonymous`: **Explicitly DENIED**.
- **Bidirectional Strongly Typed Messages**:
  - `LockStationCommand`
  - `UnlockStationCommand`
  - `PauseStationCommand`
  - `ResumeStationCommand`
  - `TimeSyncNotification` (Remaining seconds, customer name)
  - `ExtensionRequestedFromClient`
  - `AdminMaintenanceOverride`

---

## 4. Administrator Maintenance & Emergency Recovery

Gaming cafes require constant physical maintenance: installing game patches, updating GPU drivers, and resolving customer hardware issues.

1. **HotKey Emergency Override (`Ctrl + Alt + F12`)**:
   - Pressing `Ctrl + Alt + F12` on the lock screen opens a clean administrative authentication modal.
   - Attendant enters the master administrative PIN or credentials.
   - Upon successful verification, the lock screen temporarily hides for a configurable maintenance window (default: 15 minutes) without consuming billing time.
2. **Offline Fallback Watchdog**:
   - If the client PC loses connection to the backend server for longer than 3 minutes, the lock screen displays an offline notice.
   - Staff can use the emergency local master recovery key (encrypted via Windows DPAPI `LocalMachine` vault during installation) to unlock the station even during complete internet or LAN switch outages.

---

## 5. Anti-Cheat & Game Process Compatibility Guarantee

A major failure mode of poorly architected gaming cafe software is triggering anti-cheat false positives or causing game performance stuttering.

| Anti-Cheat Engine | Target Games | GCMS Compatibility Mechanism | Status |
|---|---|---|---|
| **Easy Anti-Cheat (EAC)** | Apex Legends, Fortnite, Rust | Zero DLL injection. Zero process handles opened to game binaries. | **100% COMPATIBLE** |
| **BattlEye** | PUBG: Battlegrounds, Rainbow Six Siege | Zero memory modifications. No thread injection. | **100% COMPATIBLE** |
| **Riot Vanguard** | Valorant, League of Legends | Operates strictly in user mode. No kernel drivers required. | **100% COMPATIBLE** |
| **Tencent ACE** | BGMI / PUBG Mobile Emulators | No DirectX, OpenGL, or Vulkan render hooks. | **100% COMPATIBLE** |
| **Valve VAC** | CS2, Dota 2, Team Fortress 2 | Completely isolated from Steam and game modules. | **100% COMPATIBLE** |

> [!NOTE]
> The GCMS LockScreen companion is a standard top-level desktop window. When unlocked, it renders a lightweight, GPU-accelerated HUD widget using standard Windows Presentation Framework (WPF) composition without touching game memory or display swapchains.
