# Gaming Cafe Management System (GCMS) – Client Installation & Setup Wizard

## 1. Overview & Experience Goal

Installing the Gaming Cafe Client Agent delivers a seamless, consumer-grade experience identical to installing **Google Chrome**:
- **Single Executable**: Operator copies or downloads one installer file (`GamingCafeAgentSetup-x64.exe`).
- **No Configuration Files**: Zero manual editing of JSON or text files.
- **6-Screen Guided Wizard**:
  1. **Welcome Screen**: Clean presentation, version display, prerequisites check.
  2. **Server Configuration**: Input Backend Server IP Address (or hostname) and Port.
  3. **Connection Verification**: Interactive "Test Connection" button testing HTTPS reachability and TLS handshake.
  4. **Device Registration**: Automatic hardware discovery, device code generation (`PC-XXXXXX`), and enrollment request submission.
  5. **Admin Approval Waiting**: Real-time polling waiting for the operator to approve the station in the Admin Dashboard.
  6. **Completion**: Automated installation of Windows Background Service, service start, and final confirmation.

---

## 2. Step-by-Step Operator Walkthrough

### Step 1: Launch Installer
Run `GamingCafeAgentSetup-x64.exe` with Administrator privileges on the gaming client PC.

### Step 2: Configure Server IP
Enter the local LAN IP address of your backend server (e.g. `192.168.1.100`) and port (`5000` for HTTP or `5001` for HTTPS).

### Step 3: Test Connection
Click **Test Connection**. The wizard sends an HTTP probe to `/api/health`.
- If successful, a green checkmark appears: *"Connection established successfully!"*

### Step 4: Register Station
Click **Register Device**. The wizard:
1. Generates local RSA-2048 X.509 certificate.
2. Generates deterministic hardware fingerprint hash.
3. Submits registration to `/api/devices/register`.
4. Saves initial configuration to DPAPI vault.

### Step 5: Dashboard Approval
The wizard enters the **Pending Approval** state, displaying the generated Device Code:
- The operator opens the Admin Dashboard on the Admin PC (`http://192.168.1.100:3000/pending`).
- Finds the new device and clicks **Approve Station**.
- The Setup Wizard detects the approval within 2 seconds.

### Step 6: Installation & Handshake
The wizard extracts `GamingCafe.ClientAgent.exe` to `C:\Program Files\GamingCafeAgent`, creates the `GamingCafeAgent` Windows Service, and starts it. The station immediately appears **ONLINE** in the dashboard.
