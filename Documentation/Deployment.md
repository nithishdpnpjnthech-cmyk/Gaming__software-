# Gaming Cafe Management System (GCMS) – Production Deployment Guide

## 1. System Requirements

### Backend Server & Admin PC
- **OS**: Windows Server 2022 / Windows 11 / Windows 10 x64 / Ubuntu 22.04+ Linux.
- **CPU**: 4+ Cores recommended.
- **RAM**: 8 GB minimum (16 GB for 100+ stations).
- **Storage**: 50 GB SSD for PostgreSQL and logs.
- **Database**: PostgreSQL 15+ (Local or Dedicated Host).
- **Network**: Static IPv4 address on LAN (e.g., `192.168.1.100`).

### Gaming Client PCs
- **OS**: Windows 10 x64 / Windows 11 x64 (Home, Pro, or Enterprise).
- **Privileges**: Administrator privileges for initial installation.
- **Network**: Gigabit LAN connection to same subnet as server.

---

## 2. Server Deployment Instructions

### Step 1: Database Setup
1. Install PostgreSQL and create the database:
   ```sql
   CREATE DATABASE gamingcafe;
   ```
2. Run database migration scripts in order:
   ```powershell
   psql -U postgres -d gamingcafe -f Scripts\Database\Scripts\01_schema.sql
   psql -U postgres -d gamingcafe -f Scripts\Database\Seeds\02_seeds.sql
   ```

### Step 2: Configure Server AppSettings
Navigate to `Release\Server` and copy `appsettings.template.json` to `appsettings.json`. Update your connection string:
```json
{
  "ConnectionStrings": {
    "DefaultConnection": "Host=localhost;Port=5432;Database=gamingcafe;Username=postgres;Password=YourSecurePassword"
  },
  "Jwt": {
    "SecretKey": "YOUR_STRONG_HEX_OR_BASE64_SECRET_KEY_MIN_32_BYTES",
    "Issuer": "GamingCafeServer",
    "Audience": "GamingCafeClients",
    "ExpiryMinutes": 1440
  }
}
```

### Step 3: Configure Windows Firewall
Run the provided automated script as Administrator:
```powershell
cd Release\Server
.\Configure-Firewall.ps1
```
This opens ports `5000` (HTTP), `5001` (HTTPS), and `3000` (Admin Dashboard).

### Step 4: Run Server
Start the backend server:
```powershell
.\Start-Server.ps1
```
Alternatively, install it as a permanent background service:
```powershell
.\Install-Server.ps1
```

---

## 3. Admin Dashboard Deployment

The built production web application is located in `Release\AdminDashboard`:
- Can be hosted via NGINX, IIS, Caddy, or served directly using `npx serve -s . -l 3000`.
- In standard deployment, the backend server can be configured to serve the SPA static files directly from `wwwroot`.

---

## 4. Client Agent Deployment

Distribute `Release\Client\GamingCafeAgentSetup-x64.exe` to each gaming PC via USB drive or network share:
1. Run `GamingCafeAgentSetup-x64.exe`.
2. Follow wizard instructions to complete connection and registration.
3. Approve in dashboard.
