# Gaming Cafe Management System (GCMS) – Windows Client Agent

## 1. Agent Architecture & Lifecycle

`GamingCafe.ClientAgent` is engineered as a zero-maintenance Windows Background Service using `.NET 10 Worker Service` and `Microsoft.Extensions.Hosting.WindowsServices`.

### Key Responsibilities:
1. **Background Operation**: Runs automatically under `NT AUTHORITY\SYSTEM` or local service account without keeping any terminal windows open.
2. **Deterministic Hardware Fingerprint**: Queries motherboard UUID, CPU processor ID, and BIOS serial number to prevent cloning or MAC spoofing.
3. **Telemetry Streaming**: Samples CPU, Memory, Disk, GPU load, GPU model, and currently logged-in interactive Windows session every 5 seconds.
4. **Resilient SignalR Connection**: Maintains persistent WebSocket connectivity with exponential backoff and jittered reconnects.
5. **Secure Command Execution**: Executes allowlisted commands and immediately dispatches command acknowledgment logs.

---

## 2. Directory Layout & Storage

The Agent maintains its runtime state in `C:\ProgramData\GamingCafeAgent`:
```
C:\ProgramData\GamingCafeAgent\
├── agent-config.dat         <- DPAPI-encrypted configuration vault
└── Logs\
    ├── agent-20261129.log   <- Daily Serilog rolling file log
    └── agent-20261130.log
```

---

## 3. Hardware Telemetry Provider

The `HardwareMonitor` subsystem extracts real-time station metrics:
- **CPU**: Polled via high-precision performance counters or WMI CPU load queries.
- **RAM**: Memory usage calculated from `GlobalMemoryStatusEx`.
- **Disk**: Drive `C:\` usage percent from `DriveInfo`.
- **GPU**: Direct DirectX / WMI query identifying GPU name (e.g. "NVIDIA GeForce RTX 4080") and 3D engine utilization.
- **Active Windows User**: Extracted from `WTSEnumerateSessions` / `Environment.UserName` to track customer logins.

---

## 4. Windows Service Registration

The Agent can be registered using standard Windows `sc.exe`:
```powershell
sc.exe create "GamingCafeAgent" binPath= "C:\Program Files\GamingCafeAgent\GamingCafe.ClientAgent.exe" start= auto
sc.exe description "GamingCafeAgent" "Gaming Cafe Management System Client Service"
sc.exe start "GamingCafeAgent"
```
During standard deployment, this registration is performed automatically by the Setup Wizard.
