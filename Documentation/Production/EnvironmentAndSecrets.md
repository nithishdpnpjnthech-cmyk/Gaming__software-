# Environment and secrets

Keep the database password, JWT signing key, certificate material, deployment scripts with credentials, and backups outside the repository and frontend environment. The preferred deployment uses the Windows LocalMachine certificate store and grants the dedicated server account access to the leaf private key only. Store service credentials in the organization's secret manager and inject them into the launcher. Protect the installation, log and backup directories with Windows ACLs.

The following sets process-scoped configuration for a foreground validation launch. Retrieve the stored JWT secret through the secure prompt. Keep the same strong secret across normal restarts and regenerate it at the coordinated authentication cutover to invalidate old tokens.

~~~powershell
$db = [System.Data.Common.DbConnectionStringBuilder]::new()
$db['Host'] = Read-Host 'Loopback database name present in the database certificate'
$db['Port'] = 5432
$db['Database'] = Read-Host 'Existing database name'
$db['Username'] = Read-Host 'API role'
$db['Password'] = [System.Net.NetworkCredential]::new('', (Read-Host 'API database password' -AsSecureString)).Password
$db['SSL Mode'] = 'VerifyFull'
$db['Root Certificate'] = Read-Host 'Path to trusted PostgreSQL CA PEM'
$env:ConnectionStrings__DefaultConnection = $db.ConnectionString
$env:Jwt__SecretKey = [System.Net.NetworkCredential]::new('', (Read-Host 'JWT key from the secret manager' -AsSecureString)).Password
$env:UseInMemoryDatabase = 'false'
$db.Clear()
~~~

Use at least 32 random bytes for a new JWT key. Generate and store it through your approved secret manager. Do not copy the development seed account or test secret into deployment. Process environment values are accessible to sufficiently privileged processes, so run the API under a dedicated, restricted identity. Remove prompt variables from the shell after the API exits.

Frontend configuration uses the existing `.env.example` and optional `VITE_API_BASE_URL`. That variable is public. Staff and device authentication share the existing hub and route model. The Agent uses the existing `agent_config.json` for ServerHost, ServerPort, UseHttps, display name and backend ID. Signing keys are stored within the existing machine DPAPI identity file. Installer ACLs must restrict that directory to SYSTEM and administrators. Machine DPAPI relies on those ACLs for local-user separation. Never copy any machine identity to another station.
