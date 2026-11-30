# 08 — Performance & Reliability Assessment

**Audit Date**: 2026-11-30  
**Note**: All findings below are derived from **static code inspection**. No load tests or physical hardware benchmarks have been executed (`NOT VERIFIED` in live runtime).

---

## 1. Code-Level Performance & Reliability Findings

| Area | Location | Finding & Impact |
| :--- | :--- | :--- |
| **Timer DB Write Amplification** | `SessionTimerBackgroundService.cs` + `Services.cs:1617-1666` (`SyncSessionTimersAsync`) | Runs every **2 seconds**, loads ALL active sessions with `.Include(d => d.Device).Include(p => p.Package)`, and issues an individual `UPDATE gaming_sessions SET elapsed_seconds = ...` for **every** active session. At 100 active PCs, that is 50 DB writes/sec + 100 SignalR messages/2s continuously. |
| **N+1 Queries on Heartbeat** | `Repositories.cs:180-203` (`AddNetworkInterfacesAsync`) | Loops through every NIC in `heartbeat.NetworkInterfaces` and runs `FirstOrDefaultAsync` per NIC every 5 seconds. At 100 PCs × 3 NICs, that is ~60 extra `SELECT` queries/sec. |
| **N+1 Queries on Timeout Check** | `DeviceTimeoutBackgroundService.cs:62-93` | Loops through timed-out devices every 5s and issues a separate `DeviceConnectionLogs` query and `SaveChangesAsync()` per device. |
| **Unbounded `device_heartbeats` Growth** | `AgentHub.cs:163`, `01_schema.sql:128` | Inserts 1 row per PC every 5 seconds = 17,280 rows/PC/day (~518k rows/PC/month; ~51.8M rows/month for 100 PCs). No retention, pruning job, or partitioning exists. |
| **Non-Atomic Multi-Step Transactions** | `GamingSessionService` (`Services.cs`) | Multiple `SaveChangesAsync()` calls per operation without `BeginTransactionAsync()`. Partial failures leave inconsistent financial/session state. |
| **Reconnection Storm Mitigation** | `AgentWorkerService.cs:420-423` | Heartbeat loop includes ±500ms jitter (`Random.Shared.Next(-500, 501)`). However, `EnsureSignalRConnectedAsync` uses fixed `[0, 2, 5, 10s]` reconnect delays without random jitter — simultaneous server restart across 100 PCs will trigger synchronized auth + SignalR bursts. |
| **Agent Resource Overhead** | `HardwareMonitor.cs`, `AgentWorkerService.cs` | Lightweight .NET Worker Service (5s telemetry loop). Note: `HardwareMonitor` calls `NetworkInterface.GetAllNetworkInterfaces()` every 5s even though NIC MACs rarely change, and measures only its own `Process.TotalProcessorTime` instead of system CPU. |
| **Server Log Rotation** | `Program.cs:28` | Serilog `RollingInterval.Day` has no `retainedFileCountLimit`, meaning server logs grow unboundedly over months. |
| **Connection Pooling** | `Program.cs:45` | Uses default Npgsql connection pooling (`UseNpgsql`). No explicit pool size tuning for high concurrency. |

---

## 2. Recommended Load-Test Plan

Because zero load or concurrency benchmarks have been run, execute the following progressive load test (e.g., via k6 / NBomber + SignalR client harness against real PostgreSQL) before scaling:

| Tier | Concurrent PCs | Target Workload | Key Metrics & Pass Criteria |
| :--- | :---: | :--- | :--- |
| **Tier 1 (Pilot)** | **10 PCs** | 10 SignalR connections, 2 heartbeats/s, 10 active sessions, 1 admin dashboard | API p95 < 50ms, DB CPU < 15%, 0 dropped SignalR frames over 24h soak test |
| **Tier 2 (Small Cafe)** | **25 PCs** | 25 SignalR connections, 5 heartbeats/s, 25 active sessions, 2 admin dashboards | API p95 < 75ms, zero Npgsql pool exhaustion, memory flat (< 300 MB) over 48h |
| **Tier 3 (Medium Cafe)** | **50 PCs** | 50 SignalR connections, 10 heartbeats/s, 50 active sessions + simultaneous server restart storm | Reconnect storm recovery < 15s, DB write IOPS within SSD budget, 0 lock timeouts |
| **Tier 4 (Large Arena)** | **100 PCs** | 100 SignalR connections, 20 heartbeats/s, 100 active sessions, concurrent session starts/extensions | Requires fixing `SyncSessionTimersAsync` N+1 writes first; target DB CPU < 50%, p99 < 150ms |
