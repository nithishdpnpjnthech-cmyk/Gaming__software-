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

The Agent keeps its runtime state in `C:\ProgramData\GamingCafe` (access restricted to SYSTEM and Administrators):
```
C:\ProgramData\GamingCafe\
├── identity.bin             <- DPAPI (LocalMachine) protected device identity and RSA key
├── agent_config.json        <- Server host/port written by the Setup Wizard
└── logs\
    └── agent-YYYYMMDD.log   <- Daily Serilog rolling file log (14 days)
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
sc.exe create "GamingCafeClientAgent" binPath= "\"C:\Program Files\GamingCafe\Agent\GamingCafe.ClientAgent.exe\"" start= auto DisplayName= "Gaming Cafe Client Agent"
sc.exe failure "GamingCafeClientAgent" reset= 86400 actions= restart/5000/restart/10000/restart/30000
sc.exe failureflag "GamingCafeClientAgent" 1
sc.exe start "GamingCafeClientAgent"
```
During standard deployment, this registration is performed automatically by the Setup Wizard.
