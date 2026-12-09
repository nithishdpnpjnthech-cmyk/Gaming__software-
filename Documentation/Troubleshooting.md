# Gaming Cafe Management System (GCMS) – Troubleshooting Guide

## 1. Client Agent Issues

### Symptom: Client Agent shows OFFLINE in Dashboard
- **Check 1**: Verify the `GamingCafeClientAgent` Windows Service is running:
  ```powershell
  Get-Service -Name "GamingCafeClientAgent"
  ```
- **Check 2**: Inspect Agent logs in `C:\ProgramData\GamingCafe\logs\agent-*.log` (elevated prompt; the folder is restricted to SYSTEM and Administrators).
- **Check 3**: Test LAN connectivity to server:
  ```powershell
  Test-NetConnection -ComputerName 192.168.1.100 -Port 5001
  ```
- **Check 4**: Verify TLS certificate trust. If self-signed certificates are used in development, ensure root CA is added or test via standard HTTP on port 5000.

### Symptom: Setup Wizard fails at "Test Connection"
- **Cause**: Windows Firewall blocking port 5000/5001 on the server PC.
- **Solution**: Run `Release\Server\Configure-Firewall.ps1` as Administrator on the server.

### Symptom: Setup Wizard displays "Registration Pending" indefinitely
- **Cause**: Device has not yet been approved by the cafe operator.
- **Solution**: Log into the Admin Dashboard (`http://<server-ip>:3000`), go to **Pending Approvals**, and click **Approve** on the station.

---

## 2. Server & Database Issues

### Symptom: Server fails to start with "Connection refused"
- **Cause**: PostgreSQL is not running or credentials in `appsettings.json` are incorrect.
- **Solution**:
  1. Check PostgreSQL service: `Get-Service -Name "postgresql*"`
  2. Verify credentials using `psql -U postgres -d gamingcafe`.

### Symptom: SignalR Hub connects but commands fail
- **Cause**: Token expiration or role claims missing.
- **Solution**: Check server Serilog log output in console or log directory. Ensure the device clock is synchronized with the server (NTP).

---

## 3. Useful Diagnostic Commands

| Action | Command |
|---|---|
| Restart Agent Service | `Restart-Service -Name "GamingCafeClientAgent"` |
| Query Service Status | `sc.exe query "GamingCafeClientAgent"` |
| Query Service Recovery | `sc.exe qfailure "GamingCafeClientAgent"` |
| Tail Agent Logs (elevated) | `Get-Content C:\ProgramData\GamingCafe\logs\agent-*.log -Wait -Tail 20` |
| Server Health Check (LAN) | `Invoke-RestMethod https://<server LAN IP>:5022/api/health` |
| Server Health Check (development) | `Invoke-RestMethod http://localhost:5268/api/health` |
