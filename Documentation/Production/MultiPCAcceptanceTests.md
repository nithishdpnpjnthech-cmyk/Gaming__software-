# Multi-PC acceptance tests

Status: **Blocked**. This pass had no separate Windows clients. Run the six workflows using [the lab procedure and commands](MultiPCAcceptanceTestReport.md), beginning with trusted HTTPS to port 5022 and independent enrollment on each workstation. Record approval and rejection in the operations console at `https://<server>:5022/operations.html#/approvals`. Verify active-session targeting, billing, a LAN interruption, server reboot, and upgrade/uninstall with preserved identity. Confirm port 5432 is unreachable from each station.

Acceptance requires two or more separately installed Agents with individual IDs, Windows service and interactive Lock Screen evidence, and recovery of heartbeat and session state.
