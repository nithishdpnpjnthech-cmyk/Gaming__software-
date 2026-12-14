<#
.SYNOPSIS
Completes the guarded PC 1 deployment from the reviewed release package.

.DESCRIPTION
Run this script only from an elevated Windows PowerShell console on the PC 1
host.  It intentionally does not rebuild any artifacts, alter the client
installer, reset a database, or use a TLS trust bypass.  The PostgreSQL TLS
certificate created here is separate from the existing LAN HTTPS certificate;
the latter is validated and reused unchanged.

The script uses an existing verified dump for its first isolated restore.  It
compares privacy-preserving table fingerprints of that restore with the live
database.  If data has changed, it creates and verifies a fresh protected dump
and rehearses against that instead.  All passwords are prompted locally with
Read-Host -AsSecureString, never written to the transcript or command line.

An automatic database restore is deliberately not attempted after an
operational migration has started: automatically overwriting a live database
is less safe than preserving its verified pre-migration dump for an operator
approved recovery.  Configuration and a newly-created server service are
rolled back automatically on a pre-migration failure.
#>
[CmdletBinding()]
param(
    [string]$ReleaseRoot,
    [string]$DatabaseName = 'gamingcafe_gcms',
    [string]$ApplicationDbUser = 'gcms_app',
    [string]$MaintenanceDbUser = 'postgres',
    [string]$PostgresServiceName = 'postgresql-x64-18',
    [ValidateRange(1, 65535)][int]$PostgresPort = 5432,
    # The generated PostgreSQL leaf certificate always includes 127.0.0.1.
    [string]$PostgresHost = '127.0.0.1',
    [string]$PostgresTlsLanIp,
    [string]$ServerCertificateThumbprint = '228A7BC5BCC96950B1A2D8B6E11AE1ECBACC3CD5',
    [string]$ServerHttpsHost = $env:COMPUTERNAME,
    [ValidateRange(1, 65535)][int]$ServerPort = 5022,
    [string[]]$AllowedClientCidr = @('192.168.29.226/32'),
    [string]$ExpectedProtectedBackupHash = '4D3BC3929BF3519FD7D304068203C3D2ED824F6FAA696EAD030C287DCFB16231'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$script:OperationalMigrationStarted = $false
$script:PostgresConfigurationChanged = $false
$script:CreatedGamingCafeService = $false
$script:CreatedFirewallRule = $false
$script:ServerInstallationAttempted = $false
$script:RunBackupDirectory = $null
$script:PostgresDataDirectory = $null
$script:ServerConfigPath = $null
$script:ServerConfigBackup = $null
$script:ServerConfigExisted = $false
$script:TranscriptStarted = $false

function Write-Step {
    param([Parameter(Mandatory)][string]$Message)
    Write-Host "`n== $Message ==" -ForegroundColor Cyan
}

function Assert-Administrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = [Security.Principal.WindowsPrincipal]::new($identity)
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'This deployment must be run from an elevated Windows PowerShell Administrator console.'
    }
    Write-Host "[OK] Elevated token verified: $($identity.Name)" -ForegroundColor Green
}

function Confirm-Exact {
    param([Parameter(Mandatory)][string]$Phrase, [Parameter(Mandatory)][string]$Prompt)
    $answer = Read-Host "$Prompt Type exactly: $Phrase"
    if ($answer -cne $Phrase) { throw "Confirmation was not received; required phrase: $Phrase" }
}

function Convert-SecureStringToPlainText {
    param([Parameter(Mandatory)][Security.SecureString]$SecureValue)
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($SecureValue)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

function Get-DatabasePassword {
    param([Parameter(Mandatory)][string]$UserName, [Parameter(Mandatory)][string]$Purpose)
    $secure = Read-Host "Enter PostgreSQL password for '$UserName' ($Purpose)" -AsSecureString
    $plain = Convert-SecureStringToPlainText $secure
    if ([string]::IsNullOrWhiteSpace($plain)) { throw "A non-empty password is required for '$UserName'." }
    return $plain
}

function Invoke-Native {
    param([Parameter(Mandatory)][string]$FilePath, [Parameter(Mandatory)][string[]]$Arguments, [string]$FailureMessage)
    & $FilePath @Arguments
    if ($LASTEXITCODE -ne 0) {
        if ([string]::IsNullOrWhiteSpace($FailureMessage)) { $FailureMessage = "$([IO.Path]::GetFileName($FilePath)) failed" }
        throw "$FailureMessage (exit code $LASTEXITCODE)."
    }
}

function Get-PostgresDataDirectory {
    param([Parameter(Mandatory)][string]$ServiceName)
    $service = Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction Stop
    $imagePath = [string]$service.PathName
    $match = [regex]::Match($imagePath, '(?i)(?:^|\s)-D\s+"(?<path>[^"]+)"')
    if (-not $match.Success) { $match = [regex]::Match($imagePath, "(?i)(?:^|\s)-D\s+(?<path>[^\s]+)") }
    if (-not $match.Success) { throw "Could not determine PostgreSQL data directory from service ImagePath: $imagePath" }
    $path = $match.Groups['path'].Value.Trim('"')
    if (-not (Test-Path -LiteralPath (Join-Path $path 'postgresql.conf') -PathType Leaf)) {
        throw "Resolved PostgreSQL data directory does not contain postgresql.conf: $path"
    }
    return (Resolve-Path -LiteralPath $path).Path
}

function Get-PostgresBinDirectory {
    param([Parameter(Mandatory)][string]$DataDirectory)
    $candidate = Join-Path (Split-Path -Parent $DataDirectory) 'bin'
    if (Test-Path -LiteralPath (Join-Path $candidate 'psql.exe') -PathType Leaf) { return $candidate }
    $service = Get-CimInstance Win32_Service -Filter "Name='$PostgresServiceName'" -ErrorAction Stop
    $exe = [regex]::Match([string]$service.PathName, '^\s*"(?<path>[^"]+postgres(?:\.exe)?)"', 'IgnoreCase').Groups['path'].Value
    if ($exe) {
        $fromService = Split-Path -Parent $exe
        if (Test-Path -LiteralPath (Join-Path $fromService 'psql.exe') -PathType Leaf) { return $fromService }
    }
    throw 'Could not locate the PostgreSQL bin directory containing psql.exe.'
}

function Get-ServiceAccountName {
    param([Parameter(Mandatory)][string]$ServiceName)
    $account = [string](Get-CimInstance Win32_Service -Filter "Name='$ServiceName'" -ErrorAction Stop).StartName
    switch -Regex ($account) {
        '^LocalSystem$' { return 'NT AUTHORITY\SYSTEM' }
        '^LocalService$' { return 'NT AUTHORITY\LOCAL SERVICE' }
        '^NetworkService$' { return 'NT AUTHORITY\NETWORK SERVICE' }
        default {
            if ([string]::IsNullOrWhiteSpace($account)) { throw "PostgreSQL service '$ServiceName' has no configured service identity." }
            return $account
        }
    }
}

function Get-PrimaryLanIPv4 {
    $address = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction Stop |
        Where-Object { $_.IPAddress -notlike '127.*' -and $_.PrefixOrigin -ne 'WellKnown' -and $_.AddressState -eq 'Preferred' } |
        Sort-Object InterfaceMetric |
        Select-Object -First 1
    if (-not $address) { throw 'No preferred non-loopback IPv4 address was found. Pass -PostgresTlsLanIp explicitly.' }
    return $address.IPAddress
}

function Get-InterfaceAliasForIp {
    param([Parameter(Mandatory)][string]$IpAddress)
    $entry = Get-NetIPAddress -AddressFamily IPv4 -IPAddress $IpAddress -ErrorAction Stop | Select-Object -First 1
    if (-not $entry) { throw "Could not find an active interface for $IpAddress." }
    $adapter = Get-NetAdapter -InterfaceIndex $entry.InterfaceIndex -ErrorAction Stop
    if ($adapter.Status -ne 'Up') { throw "The interface for $IpAddress is not up: $($adapter.Name)" }
    return $adapter.Name
}

function Test-ReleaseHashes {
    param([Parameter(Mandatory)][string]$Root)
    $manifest = Join-Path $Root 'SHA256SUMS.txt'
    if (-not (Test-Path -LiteralPath $manifest -PathType Leaf)) { throw "Release hash manifest not found: $manifest" }
    $total = 0; $failed = New-Object 'System.Collections.Generic.List[string]'
    foreach ($line in Get-Content -LiteralPath $manifest) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $parts = $line -split '\s+', 2
        if ($parts.Count -ne 2) { $failed.Add("Malformed manifest entry: $line"); continue }
        $relative = $parts[1].Trim().TrimStart('*')
        $file = Join-Path $Root $relative
        $total++
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { $failed.Add("Missing: $relative"); continue }
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne $parts[0].Trim().ToUpperInvariant()) { $failed.Add("Hash mismatch: $relative") }
    }
    if ($failed.Count) { throw "Release integrity verification failed: $($failed -join '; ')" }
    Write-Host "[OK] Release integrity verified: $total SHA-256 entries." -ForegroundColor Green
}

function Backup-PostgresConfiguration {
    param([Parameter(Mandatory)][string]$DataDirectory, [Parameter(Mandatory)][string]$Destination)
    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    foreach ($name in @('postgresql.conf', 'pg_hba.conf')) {
        $source = Join-Path $DataDirectory $name
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw "Required PostgreSQL configuration file is missing: $source" }
        Copy-Item -LiteralPath $source -Destination (Join-Path $Destination $name) -Force
    }
    Get-ChildItem -LiteralPath $Destination -File | Get-FileHash -Algorithm SHA256 |
        ForEach-Object { "$($_.Hash)  $($_.Path)" } | Set-Content -LiteralPath (Join-Path $Destination 'SHA256SUMS.txt') -Encoding ASCII
}

function Test-ConfigurationBackup {
    param([Parameter(Mandatory)][string]$Path)
    foreach ($name in @('postgresql.conf', 'pg_hba.conf')) {
        if (-not (Test-Path -LiteralPath (Join-Path $Path $name) -PathType Leaf)) { throw "Configuration backup is incomplete: $Path" }
    }
    $manifest = Join-Path $Path 'SHA256SUMS.txt'
    if (Test-Path -LiteralPath $manifest -PathType Leaf) {
        foreach ($line in Get-Content -LiteralPath $manifest) {
            if ([string]::IsNullOrWhiteSpace($line)) { continue }
            $parts = $line -split '\s+', 2
            if ($parts.Count -ne 2 -or -not (Test-Path -LiteralPath $parts[1] -PathType Leaf)) { throw "Invalid configuration-backup manifest entry: $line" }
            if ((Get-FileHash -LiteralPath $parts[1] -Algorithm SHA256).Hash -cne $parts[0]) { throw "Configuration backup hash mismatch: $($parts[1])" }
        }
    }
    Write-Host "[OK] PostgreSQL configuration backup verified: $Path" -ForegroundColor Green
}

function Set-PostgresConfigurationValue {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][string]$Value)
    $lines = [System.Collections.Generic.List[string]](Get-Content -LiteralPath $Path)
    $pattern = '^\s*#?\s*' + [regex]::Escape($Name) + '\s*='
    $replacement = "$Name = $Value"
    $changed = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match $pattern) { $lines[$i] = $replacement; $changed = $true; break }
    }
    if (-not $changed) { $lines.Add($replacement) }
    Set-Content -LiteralPath $Path -Value $lines -Encoding ASCII
}

function Protect-PostgresKeyMaterial {
    param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$ServiceAccount)
    $serverKey = Join-Path $Directory 'server.key'
    $caKey = Join-Path $Directory 'ca.key'
    foreach ($path in @($Directory, $serverKey, $caKey)) { if (-not (Test-Path -LiteralPath $path)) { throw "TLS material is missing: $path" } }
    & icacls.exe $Directory /inheritance:r /grant:r '*S-1-5-18:(OI)(CI)F' '*S-1-5-32-544:(OI)(CI)F' "${ServiceAccount}:(OI)(CI)RX" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not protect the PostgreSQL TLS directory ACL.' }
    & icacls.exe $serverKey /inheritance:r /grant:r '*S-1-5-18:R' '*S-1-5-32-544:R' "${ServiceAccount}:R" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not protect the PostgreSQL server private key ACL.' }
    & icacls.exe $caKey /inheritance:r /grant:r '*S-1-5-18:R' '*S-1-5-32-544:R' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not protect the PostgreSQL CA private key ACL.' }
    $acl = Get-Acl -LiteralPath $serverKey
    if (-not @($acl.Access | Where-Object { $_.IdentityReference.Value -ieq $ServiceAccount -and $_.FileSystemRights.ToString().Contains('Read') }).Count) {
        throw "PostgreSQL service account '$ServiceAccount' was not granted read access to server.key."
    }
}

function New-PostgresTlsMaterial {
    param([Parameter(Mandatory)][string]$DataDirectory, [Parameter(Mandatory)][string]$BinDirectory,
          [Parameter(Mandatory)][string]$HostName, [Parameter(Mandatory)][string]$LanIp,
          [Parameter(Mandatory)][string]$ServiceAccount, [Parameter(Mandatory)][string]$Stamp)
    $openssl = Join-Path $BinDirectory 'openssl.exe'
    if (-not (Test-Path -LiteralPath $openssl -PathType Leaf)) { $openssl = (Get-Command openssl.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source) }
    if (-not $openssl -or -not (Test-Path -LiteralPath $openssl -PathType Leaf)) { throw 'OpenSSL was not found. PostgreSQL TLS key material cannot be generated safely.' }
    $directory = Join-Path $DataDirectory "gcms-tls-$Stamp"
    if (Test-Path -LiteralPath $directory) { throw "Refusing to overwrite TLS material directory: $directory" }
    New-Item -ItemType Directory -Path $directory | Out-Null
    $config = Join-Path $directory 'openssl-server.cnf'
    @"
[req]
prompt = no
distinguished_name = dn
req_extensions = req_ext
[dn]
CN = $HostName
[req_ext]
subjectAltName = @alt_names
keyUsage = critical,digitalSignature,keyEncipherment
extendedKeyUsage = serverAuth
[v3_ca]
basicConstraints = critical,CA:true,pathlen:0
keyUsage = critical,keyCertSign,cRLSign
subjectKeyIdentifier = hash
[v3_server]
basicConstraints = critical,CA:false
keyUsage = critical,digitalSignature,keyEncipherment
extendedKeyUsage = serverAuth
subjectAltName = @alt_names
authorityKeyIdentifier = keyid,issuer
[alt_names]
DNS.1 = $HostName
DNS.2 = localhost
IP.1 = 127.0.0.1
IP.2 = $LanIp
"@ | Set-Content -LiteralPath $config -Encoding ASCII
    Invoke-Native $openssl @('genrsa', '-out', (Join-Path $directory 'ca.key'), '4096') 'Could not generate PostgreSQL TLS CA key'
    Invoke-Native $openssl @('req', '-x509', '-new', '-sha256', '-days', '3650', '-key', (Join-Path $directory 'ca.key'), '-out', (Join-Path $directory 'ca.crt'), '-config', $config, '-extensions', 'v3_ca') 'Could not generate PostgreSQL TLS CA certificate'
    Invoke-Native $openssl @('genrsa', '-out', (Join-Path $directory 'server.key'), '3072') 'Could not generate PostgreSQL TLS server key'
    Invoke-Native $openssl @('req', '-new', '-key', (Join-Path $directory 'server.key'), '-out', (Join-Path $directory 'server.csr'), '-config', $config) 'Could not generate PostgreSQL TLS certificate request'
    Invoke-Native $openssl @('x509', '-req', '-sha256', '-days', '825', '-in', (Join-Path $directory 'server.csr'), '-CA', (Join-Path $directory 'ca.crt'), '-CAkey', (Join-Path $directory 'ca.key'), '-CAcreateserial', '-out', (Join-Path $directory 'server.crt'), '-extfile', $config, '-extensions', 'v3_server') 'Could not sign PostgreSQL TLS server certificate'
    Invoke-Native $openssl @('verify', '-CAfile', (Join-Path $directory 'ca.crt'), (Join-Path $directory 'server.crt')) 'Generated PostgreSQL server certificate did not verify against its CA'
    Remove-Item -LiteralPath (Join-Path $directory 'server.csr') -Force
    Protect-PostgresKeyMaterial -Directory $directory -ServiceAccount $ServiceAccount
    Write-Host "[OK] PostgreSQL TLS CA and leaf certificate generated in $directory" -ForegroundColor Green
    return $directory
}

function Invoke-Psql {
    param([Parameter(Mandatory)][string]$PsqlPath, [Parameter(Mandatory)][string]$DatabaseHost,
          [Parameter(Mandatory)][int]$Port, [Parameter(Mandatory)][string]$Database,
          [Parameter(Mandatory)][string]$User, [Parameter(Mandatory)][string]$Password,
          [Parameter(Mandatory)][string]$Sql, [string]$RootCertificate, [switch]$VerifyFull)
    $prior = @{}
    foreach ($name in @('PGPASSWORD','PGSSLMODE','PGSSLROOTCERT')) { $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
    try {
        $env:PGPASSWORD = $Password
        if ($VerifyFull) {
            $env:PGSSLMODE = 'verify-full'
            $env:PGSSLROOTCERT = $RootCertificate
        }
        $output = & $PsqlPath -X -w -A -t -v ON_ERROR_STOP=1 -h $DatabaseHost -p $Port -U $User -d $Database -c $Sql 2>&1
        if ($LASTEXITCODE -ne 0) { throw "PostgreSQL command failed (exit code $LASTEXITCODE): $($output -join ' ')" }
        return @($output | ForEach-Object { $_.ToString().Trim() } | Where-Object { $_ })
    }
    finally {
        foreach ($name in $prior.Keys) { if ($null -eq $prior[$name]) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue } else { Set-Item "Env:$name" $prior[$name] } }
    }
}

function New-ConnectionString {
    param([string]$DatabaseHost, [int]$Port, [string]$Database, [string]$User, [string]$Password, [string]$RootCertificate)
    $builder = [System.Data.Common.DbConnectionStringBuilder]::new()
    $builder['Host'] = $DatabaseHost; $builder['Port'] = $Port; $builder['Database'] = $Database
    $builder['Username'] = $User; $builder['Password'] = $Password; $builder['SSL Mode'] = 'VerifyFull'
    $builder['Root Certificate'] = $RootCertificate
    return $builder.get_ConnectionString()
}

function Get-OperationalSnapshot {
    param([string]$PsqlPath, [string]$DatabaseHost, [int]$Port, [string]$Database, [string]$User, [string]$Password, [string]$RootCertificate, [switch]$VerifyFull)
    $tables = @('customers','devices','gaming_sessions','session_invoices','session_payments','session_rates','roles','permissions')
    $statements = foreach ($table in $tables) {
        "SELECT '$table|' || count(*) || '|' || COALESCE(md5(string_agg(md5(row_to_json(t)::text), '' ORDER BY id::text)), 'empty') FROM $table t;"
    }
    $statements += "SELECT 'session_state|' || session_status || '|' || count(*) FROM gaming_sessions GROUP BY session_status ORDER BY session_status;"
    $result = Invoke-Psql -PsqlPath $PsqlPath -DatabaseHost $DatabaseHost -Port $Port -Database $Database -User $User -Password $Password -Sql ($statements -join [Environment]::NewLine) -RootCertificate $RootCertificate -VerifyFull:$VerifyFull
    return @($result | Sort-Object)
}

function Assert-NoPaidSessions {
    param([string]$PsqlPath, [string]$DatabaseHost, [int]$Port, [string]$Database, [string]$User, [string]$Password, [string]$RootCertificate, [switch]$VerifyFull)
    $result = Invoke-Psql -PsqlPath $PsqlPath -DatabaseHost $DatabaseHost -Port $Port -Database $Database -User $User -Password $Password -Sql "SELECT count(*) FROM gaming_sessions WHERE session_status IN ('CREATED','ACTIVE','PAUSED');" -RootCertificate $RootCertificate -VerifyFull:$VerifyFull
    $sessionCount = [int]::Parse([string](@($result)[0]), [Globalization.CultureInfo]::InvariantCulture)
    if ($sessionCount -ne 0) { throw "Refusing deployment: $sessionCount created, active, or paused session(s) exist." }
    Write-Host '[OK] No created, active, or paused sessions exist.' -ForegroundColor Green
}

function Test-BackupArchive {
    param([string]$PgRestorePath, [string]$BackupFile)
    if (-not (Test-Path -LiteralPath $BackupFile -PathType Leaf) -or (Get-Item -LiteralPath $BackupFile).Length -eq 0) { throw "Backup archive is missing or empty: $BackupFile" }
    & $PgRestorePath -l $BackupFile | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "PostgreSQL archive listing failed: $BackupFile" }
    $hash = (Get-FileHash -LiteralPath $BackupFile -Algorithm SHA256).Hash
    $sidecar = "$BackupFile.sha256"
    if (Test-Path -LiteralPath $sidecar -PathType Leaf) {
        $expected = ((Get-Content -LiteralPath $sidecar -Raw).Trim() -split '\s+')[0]
        if ($expected -cne $hash) { throw "Backup checksum mismatch: $BackupFile" }
    }
    return $hash
}

function New-ProtectedBackup {
    param([string]$PgDumpPath, [string]$PgRestorePath, [string]$BackupDirectory, [string]$DatabaseHost, [int]$Port,
          [string]$Database, [string]$User, [string]$Password, [string]$RootCertificate)
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $file = Join-Path $BackupDirectory "${Database}_${stamp}.dump"
    if (Test-Path -LiteralPath $file) { throw "Refusing to overwrite backup: $file" }
    New-Item -ItemType Directory -Path $BackupDirectory -Force | Out-Null
    $prior = @{}; foreach ($name in @('PGPASSWORD','PGSSLMODE','PGSSLROOTCERT')) { $prior[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
    try {
        $env:PGPASSWORD = $Password; $env:PGSSLMODE = 'verify-full'; $env:PGSSLROOTCERT = $RootCertificate
        Invoke-Native $PgDumpPath @('-h',$DatabaseHost,'-p',$Port,'-U',$User,'-F','c','-b','--no-owner','--no-privileges','-f',$file,$Database) 'Fresh protected PostgreSQL backup failed'
    } finally { foreach ($name in $prior.Keys) { if ($null -eq $prior[$name]) { Remove-Item "Env:$name" -ErrorAction SilentlyContinue } else { Set-Item "Env:$name" $prior[$name] } } }
    $hash = Test-BackupArchive -PgRestorePath $PgRestorePath -BackupFile $file
    "$hash  $(Split-Path -Leaf $file)" | Set-Content -LiteralPath "$file.sha256" -Encoding ASCII
    & icacls.exe $file /inheritance:r /grant:r '*S-1-5-18:R' '*S-1-5-32-544:F' | Out-Null
    & icacls.exe "$file.sha256" /inheritance:r /grant:r '*S-1-5-18:R' '*S-1-5-32-544:F' | Out-Null
    Write-Host "[OK] Fresh protected backup verified: $file" -ForegroundColor Green
    return $file
}

function New-RehearsalDatabase {
    param([string]$PsqlPath, [string]$PgRestorePath, [string]$DatabaseHost, [int]$Port, [string]$MaintenanceUser,
          [string]$Password, [string]$RootCertificate, [string]$BackupFile, [string]$Name)
    if ($Name -notmatch '^[A-Za-z0-9_]+$') { throw "Unsafe rehearsal database name: $Name" }
    Invoke-Psql -PsqlPath $PsqlPath -DatabaseHost $DatabaseHost -Port $Port -Database 'postgres' -User $MaintenanceUser -Password $Password -Sql "CREATE DATABASE `"$Name`";" -RootCertificate $RootCertificate -VerifyFull | Out-Null
    $prior = @{}; foreach ($envName in @('PGPASSWORD','PGSSLMODE','PGSSLROOTCERT')) { $prior[$envName] = [Environment]::GetEnvironmentVariable($envName, 'Process') }
    try {
        $env:PGPASSWORD = $Password; $env:PGSSLMODE = 'verify-full'; $env:PGSSLROOTCERT = $RootCertificate
        Invoke-Native $PgRestorePath @('--exit-on-error','--no-owner','--no-privileges','-h',$DatabaseHost,'-p',$Port,'-U',$MaintenanceUser,'-d',$Name,$BackupFile) "Restore into isolated rehearsal database '$Name' failed"
    } finally { foreach ($envName in $prior.Keys) { if ($null -eq $prior[$envName]) { Remove-Item "Env:$envName" -ErrorAction SilentlyContinue } else { Set-Item "Env:$envName" $prior[$envName] } } }
    Write-Host "[OK] Isolated rehearsal database restored: $Name" -ForegroundColor Green
}

function Invoke-PackagedMigration {
    param([string]$ScriptPath, [string]$PsqlPath, [string]$ConnectionString, [string]$ExpectedDatabase,
          [string]$RootCertificate, [switch]$Operational)
    $arguments = @{ ConnectionString = $ConnectionString; ExpectedDatabase = $ExpectedDatabase; PsqlPath = $PsqlPath }
    if ($Operational) { $arguments['AllowSourceDatabase'] = $true }
    $priorSslMode = [Environment]::GetEnvironmentVariable('PGSSLMODE', 'Process')
    $priorSslRoot = [Environment]::GetEnvironmentVariable('PGSSLROOTCERT', 'Process')
    try {
        # The packaged guard invokes psql for target identity; make that guard
        # use the same VerifyFull policy as the migration bundle itself.
        $env:PGSSLMODE = 'verify-full'
        $env:PGSSLROOTCERT = $RootCertificate
        & $ScriptPath @arguments
        if ($LASTEXITCODE -ne 0) { throw "Packaged migration wrapper failed for '$ExpectedDatabase' (exit code $LASTEXITCODE)." }
    }
    finally {
        if ($null -eq $priorSslMode) { Remove-Item Env:PGSSLMODE -ErrorAction SilentlyContinue } else { $env:PGSSLMODE = $priorSslMode }
        if ($null -eq $priorSslRoot) { Remove-Item Env:PGSSLROOTCERT -ErrorAction SilentlyContinue } else { $env:PGSSLROOTCERT = $priorSslRoot }
    }
}

function Restore-PostgresConfiguration {
    if (-not $script:PostgresConfigurationChanged -or -not $script:RunBackupDirectory -or -not $script:PostgresDataDirectory) { return }
    Write-Warning "Restoring this run's PostgreSQL configuration backup."
    foreach ($name in @('postgresql.conf','pg_hba.conf')) {
        Copy-Item -LiteralPath (Join-Path $script:RunBackupDirectory $name) -Destination (Join-Path $script:PostgresDataDirectory $name) -Force
    }
    try { Restart-Service -Name $PostgresServiceName -Force -ErrorAction Stop; (Get-Service -Name $PostgresServiceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(45)) }
    catch { Write-Error "Automatic PostgreSQL configuration rollback could not restart the service: $($_.Exception.Message)" }
}

function Rollback-NewServerInstall {
    if (-not $script:ServerInstallationAttempted) { return }
    if ($script:CreatedGamingCafeService) {
        Write-Warning 'Stopping and removing the service created by this run because readiness did not succeed.'
        Stop-Service -Name 'GamingCafeServer' -Force -ErrorAction SilentlyContinue
        & sc.exe delete GamingCafeServer | Out-Null
    }
    # Installation is refused when a pre-existing rule is present, so a rule
    # with this reserved name at this point can only have been created by us.
    Remove-NetFirewallRule -Name "GamingCafe-LanHttps-$ServerPort" -ErrorAction SilentlyContinue
    if ($script:ServerConfigExisted -and $script:ServerConfigBackup) { Copy-Item -LiteralPath $script:ServerConfigBackup -Destination $script:ServerConfigPath -Force }
    elseif ($script:ServerConfigPath -and (Test-Path -LiteralPath $script:ServerConfigPath)) { Remove-Item -LiteralPath $script:ServerConfigPath -Force }
}

try {
    Assert-Administrator
    $projectRoot = Split-Path -Parent (Split-Path -Parent (Split-Path -Parent $PSScriptRoot))
    if ([string]::IsNullOrWhiteSpace($ReleaseRoot)) { $ReleaseRoot = Join-Path $projectRoot 'Release\GamingCafe-Production-20261209-111621' }
    $ReleaseRoot = (Resolve-Path -LiteralPath $ReleaseRoot -ErrorAction Stop).Path
    $serverRoot = Join-Path $ReleaseRoot 'Server'
    foreach ($required in @('GamingCafe.Api.exe','GamingCafe.Migrations.exe','Scripts\Apply-Migrations.ps1','Scripts\Install-Server.ps1','Templates\appsettings.template.json')) {
        if (-not (Test-Path -LiteralPath (Join-Path $serverRoot $required) -PathType Leaf)) { throw "Release is incomplete; missing Server\\$required" }
    }
    Test-ReleaseHashes -Root $ReleaseRoot
    $status = Get-Content -LiteralPath (Join-Path $ReleaseRoot 'RELEASE_STATUS.md') -Raw
    # Builds made before the label change say "UNSIGNED RELEASE CANDIDATE"; current builds say "UNSIGNED INTERNAL TESTING CANDIDATE".
    if ($status -match '(?i)UNSIGNED (?:INTERNAL TESTING|RELEASE) CANDIDATE') {
        Write-Warning 'This release is an unsigned controlled-acceptance candidate, not approved for unrestricted commercial distribution.'
        Confirm-Exact -Phrase 'USE CONTROLLED ACCEPTANCE RELEASE' -Prompt 'Release gate acknowledged.'
    }

    $logDirectory = Join-Path $env:ProgramData 'GamingCafe\DeploymentLogs'
    New-Item -ItemType Directory -Path $logDirectory -Force | Out-Null
    $logPath = Join-Path $logDirectory ('Complete-Pc1Deployment-' + (Get-Date -Format 'yyyyMMdd_HHmmss') + '.log')
    Start-Transcript -LiteralPath $logPath -Force | Out-Null; $script:TranscriptStarted = $true
    Write-Host "Sanitized deployment transcript: $logPath" -ForegroundColor DarkGray

    Write-Step 'Shared PostgreSQL maintenance safety verification'
    $pgService = Get-Service -Name $PostgresServiceName -ErrorAction Stop
    if ($pgService.Status -ne 'Running') { throw "PostgreSQL service '$PostgresServiceName' is not running." }
    $script:PostgresDataDirectory = Get-PostgresDataDirectory -ServiceName $PostgresServiceName
    $pgBin = Get-PostgresBinDirectory -DataDirectory $script:PostgresDataDirectory
    $psql = Join-Path $pgBin 'psql.exe'; $pgRestore = Join-Path $pgBin 'pg_restore.exe'; $pgDump = Join-Path $pgBin 'pg_dump.exe'
    foreach ($tool in @($psql,$pgRestore,$pgDump)) { if (-not (Test-Path -LiteralPath $tool -PathType Leaf)) { throw "Required PostgreSQL tool is missing: $tool" } }
    if ([string]::IsNullOrWhiteSpace($PostgresTlsLanIp)) { $PostgresTlsLanIp = Get-PrimaryLanIPv4 }
    [void][Net.IPAddress]::Parse($PostgresTlsLanIp)
    $interfaceAlias = Get-InterfaceAliasForIp -IpAddress $PostgresTlsLanIp
    $postgresServiceAccount = Get-ServiceAccountName -ServiceName $PostgresServiceName
    Write-Host "[OK] PostgreSQL service, data directory, service account, and LAN interface verified." -ForegroundColor Green

    $maintenancePassword = Get-DatabasePassword -UserName $MaintenanceDbUser -Purpose 'maintenance verification, backup, rehearsal, and migrations'
    $applicationPassword = Get-DatabasePassword -UserName $ApplicationDbUser -Purpose 'VerifyFull application readiness'
    $preTlsConnections = Invoke-Psql -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database 'postgres' -User $MaintenanceDbUser -Password $maintenancePassword -Sql "SELECT count(*) FROM pg_stat_activity WHERE pid <> pg_backend_pid() AND backend_type = 'client backend';"
    $otherClientConnectionCount = [int]::Parse([string](@($preTlsConnections)[0]), [Globalization.CultureInfo]::InvariantCulture)
    if ($otherClientConnectionCount -ne 0) { throw "Shared PostgreSQL safety check failed: $otherClientConnectionCount other client connection(s) are active." }
    Write-Host '[OK] No other PostgreSQL client connections are active.' -ForegroundColor Green

    Write-Step 'Existing PostgreSQL configuration backup verification'
    $tlsBackupRoot = Join-Path $env:ProgramData 'GamingCafe\PostgreSqlTlsBackup'
    $existingConfigBackup = Get-ChildItem -LiteralPath $tlsBackupRoot -Directory -ErrorAction Stop | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if (-not $existingConfigBackup) { throw "No existing PostgreSQL TLS configuration backup was found under $tlsBackupRoot" }
    Test-ConfigurationBackup -Path $existingConfigBackup.FullName
    $stamp = Get-Date -Format 'yyyyMMdd_HHmmss'
    $script:RunBackupDirectory = Join-Path $tlsBackupRoot "before-$stamp"
    Backup-PostgresConfiguration -DataDirectory $script:PostgresDataDirectory -Destination $script:RunBackupDirectory
    Test-ConfigurationBackup -Path $script:RunBackupDirectory

    Write-Step 'PostgreSQL TLS configuration'
    Confirm-Exact -Phrase 'RESTART SHARED POSTGRESQL' -Prompt "This will restart '$PostgresServiceName' after installing TLS material."
    $pgTlsDirectory = New-PostgresTlsMaterial -DataDirectory $script:PostgresDataDirectory -BinDirectory $pgBin -HostName $ServerHttpsHost -LanIp $PostgresTlsLanIp -ServiceAccount $postgresServiceAccount -Stamp $stamp
    $postgresqlConf = Join-Path $script:PostgresDataDirectory 'postgresql.conf'
    Set-PostgresConfigurationValue -Path $postgresqlConf -Name 'ssl' -Value "'on'"
    Set-PostgresConfigurationValue -Path $postgresqlConf -Name 'ssl_cert_file' -Value ("'" + (Join-Path $pgTlsDirectory 'server.crt').Replace('\','/') + "'")
    Set-PostgresConfigurationValue -Path $postgresqlConf -Name 'ssl_key_file' -Value ("'" + (Join-Path $pgTlsDirectory 'server.key').Replace('\','/') + "'")
    Set-PostgresConfigurationValue -Path $postgresqlConf -Name 'ssl_min_protocol_version' -Value "'TLSv1.2'"
    $script:PostgresConfigurationChanged = $true
    Restart-Service -Name $PostgresServiceName -Force -ErrorAction Stop
    (Get-Service -Name $PostgresServiceName).WaitForStatus('Running', [TimeSpan]::FromSeconds(45))
    $pgTlsCa = Join-Path $pgTlsDirectory 'ca.crt'
    $tlsState = Invoke-Psql -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database $DatabaseName -User $ApplicationDbUser -Password $applicationPassword -Sql "SELECT current_database() || '|' || current_user || '|' || (SELECT ssl FROM pg_stat_ssl WHERE pid = pg_backend_pid()) || '|' || current_setting('ssl');" -RootCertificate $pgTlsCa -VerifyFull
    if ($tlsState[0] -notmatch "^$([regex]::Escape($DatabaseName))\|$([regex]::Escape($ApplicationDbUser))\|t\|on$") { throw "VerifyFull application connection did not report TLS on: $($tlsState -join ' ')" }
    Write-Host '[OK] PostgreSQL VerifyFull connection validated for gcms_app.' -ForegroundColor Green

    Write-Step 'Backup validity and isolated migration rehearsal'
    Assert-NoPaidSessions -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database $DatabaseName -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -VerifyFull
    $liveSnapshot = Get-OperationalSnapshot -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database $DatabaseName -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -VerifyFull
    $backupDirectory = Join-Path $env:ProgramData 'GamingCafe\Backups'
    $checkpointBackup = Join-Path $backupDirectory 'gamingcafe_gcms_20261209_110237.dump'
    $backupFile = if (Test-Path -LiteralPath $checkpointBackup) { $checkpointBackup } else { Get-ChildItem -LiteralPath $backupDirectory -Filter 'gamingcafe_gcms_*.dump' | Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName }
    if (-not $backupFile) { throw "No protected backup archive was found under $backupDirectory" }
    $backupHash = Test-BackupArchive -PgRestorePath $pgRestore -BackupFile $backupFile
    if ((Split-Path -Leaf $backupFile) -eq 'gamingcafe_gcms_20261209_110237.dump' -and $backupHash -cne $ExpectedProtectedBackupHash) { throw 'The checkpoint protected backup hash does not match the reviewed value.' }
    Write-Host "[OK] Existing protected backup archive validated: $backupFile" -ForegroundColor Green
    $comparisonDatabase = "gcms_rehearsal_$stamp"
    New-RehearsalDatabase -PsqlPath $psql -PgRestorePath $pgRestore -DatabaseHost $PostgresHost -Port $PostgresPort -MaintenanceUser $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -BackupFile $backupFile -Name $comparisonDatabase
    $restoredSnapshot = Get-OperationalSnapshot -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database $comparisonDatabase -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -VerifyFull
    $rehearsalDatabase = $comparisonDatabase
    if (Compare-Object -ReferenceObject $liveSnapshot -DifferenceObject $restoredSnapshot) {
        Write-Warning 'Live operational data differs from the existing protected backup. A fresh protected backup is required.'
        $backupFile = New-ProtectedBackup -PgDumpPath $pgDump -PgRestorePath $pgRestore -BackupDirectory $backupDirectory -DatabaseHost $PostgresHost -Port $PostgresPort -Database $DatabaseName -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa
        $rehearsalDatabase = "gcms_rehearsal_${stamp}_fresh"
        New-RehearsalDatabase -PsqlPath $psql -PgRestorePath $pgRestore -DatabaseHost $PostgresHost -Port $PostgresPort -MaintenanceUser $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -BackupFile $backupFile -Name $rehearsalDatabase
        $restoredSnapshot = Get-OperationalSnapshot -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database $rehearsalDatabase -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -VerifyFull
        if (Compare-Object -ReferenceObject $liveSnapshot -DifferenceObject $restoredSnapshot) { throw 'Fresh backup restore did not preserve the operational-data snapshot.' }
    }
    Write-Host '[OK] Restored isolated database preserves all reviewed core data fingerprints and session states.' -ForegroundColor Green
    $rehearsalConnection = New-ConnectionString -DatabaseHost $PostgresHost -Port $PostgresPort -Database $rehearsalDatabase -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa
    Invoke-PackagedMigration -ScriptPath (Join-Path $serverRoot 'Scripts\Apply-Migrations.ps1') -PsqlPath $psql -ConnectionString $rehearsalConnection -ExpectedDatabase $rehearsalDatabase -RootCertificate $pgTlsCa
    $postRehearsalSnapshot = Get-OperationalSnapshot -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database $rehearsalDatabase -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -VerifyFull
    if (Compare-Object -ReferenceObject $restoredSnapshot -DifferenceObject $postRehearsalSnapshot) { throw 'Migration rehearsal altered protected operational-data fingerprints or session states.' }
    Write-Host '[OK] Isolated migration rehearsal passed with preserved core data.' -ForegroundColor Green

    Write-Step 'Operational migration'
    $beforeOperationalMigration = Get-OperationalSnapshot -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database $DatabaseName -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -VerifyFull
    if (Compare-Object -ReferenceObject $liveSnapshot -DifferenceObject $beforeOperationalMigration) { throw 'Operational data changed during rehearsal. No migration was applied; rerun this script from the backup/rehearsal stage.' }
    Assert-NoPaidSessions -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database $DatabaseName -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -VerifyFull
    Confirm-Exact -Phrase 'APPLY OPERATIONAL MIGRATIONS' -Prompt "The verified target is '$DatabaseName'."
    $operationalConnection = New-ConnectionString -DatabaseHost $PostgresHost -Port $PostgresPort -Database $DatabaseName -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa
    $script:OperationalMigrationStarted = $true
    Invoke-PackagedMigration -ScriptPath (Join-Path $serverRoot 'Scripts\Apply-Migrations.ps1') -PsqlPath $psql -ConnectionString $operationalConnection -ExpectedDatabase $DatabaseName -RootCertificate $pgTlsCa -Operational
    $afterOperationalMigration = Get-OperationalSnapshot -PsqlPath $psql -DatabaseHost $PostgresHost -Port $PostgresPort -Database $DatabaseName -User $MaintenanceDbUser -Password $maintenancePassword -RootCertificate $pgTlsCa -VerifyFull
    if (Compare-Object -ReferenceObject $beforeOperationalMigration -DifferenceObject $afterOperationalMigration) { throw 'Operational migration completed but altered protected core data fingerprints or session states. Service installation was not attempted; use the verified pre-migration backup for operator-approved recovery.' }
    Write-Host '[OK] Operational migrations completed and protected data verification passed.' -ForegroundColor Green

    Write-Step 'GamingCafeServer installation and HTTPS readiness'
    . (Join-Path $serverRoot 'Scripts\Test-LanCertificate.ps1')
    $serverCertificateThumbprint = Get-LanCertificateThumbprint -Thumbprint $ServerCertificateThumbprint
    $serverCertificate = Get-Item -LiteralPath ("Cert:\LocalMachine\My\" + $serverCertificateThumbprint) -ErrorAction Stop
    Assert-LanCertificate -Certificate $serverCertificate -ServerHostname $ServerHttpsHost -ServerIp ([Net.IPAddress]::Parse($PostgresTlsLanIp))
    if (-not $serverCertificate.Verify()) { throw 'The existing LAN HTTPS certificate is not locally trusted. Restore its existing public trust chain; this script will not bypass validation.' }
    if (Get-Service -Name 'GamingCafeServer' -ErrorAction SilentlyContinue) { throw 'GamingCafeServer already exists. This script refuses to overwrite an existing installation.' }
    if (Get-NetFirewallRule -Name "GamingCafe-LanHttps-$ServerPort" -ErrorAction SilentlyContinue) { throw "A pre-existing managed firewall rule exists for port $ServerPort. This script refuses to replace it." }
    $script:ServerConfigPath = Join-Path $serverRoot 'appsettings.json'
    $script:ServerConfigExisted = Test-Path -LiteralPath $script:ServerConfigPath
    if ($script:ServerConfigExisted) {
        $script:ServerConfigBackup = "$($script:ServerConfigPath).before-$stamp.bak"
        Copy-Item -LiteralPath $script:ServerConfigPath -Destination $script:ServerConfigBackup -ErrorAction Stop
        Confirm-Exact -Phrase 'REPLACE SERVER CONFIGURATION' -Prompt "Existing release server configuration was backed up to '$script:ServerConfigBackup'."
    }
    $script:ServerInstallationAttempted = $true
    & (Join-Path $serverRoot 'Scripts\Install-Server.ps1') -DbHost $PostgresHost -DbPort $PostgresPort -DbName $DatabaseName -DbUser $ApplicationDbUser -DbPassword $applicationPassword -DbRootCertificate $pgTlsCa -ServerPort $ServerPort -CertificateThumbprint $serverCertificateThumbprint -RemoteAddress $AllowedClientCidr -InterfaceAlias $interfaceAlias -ApproveFirewallChange -ForceOverwriteConfig:$script:ServerConfigExisted
    if ($LASTEXITCODE -ne 0) { throw "GamingCafeServer installation failed (exit code $LASTEXITCODE)." }
    $script:CreatedGamingCafeService = $true; $script:CreatedFirewallRule = $true
    & icacls.exe $script:ServerConfigPath /inheritance:r /grant:r '*S-1-5-18:R' '*S-1-5-32-544:F' | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not restrict the generated server configuration ACL.' }
    Start-Service -Name 'GamingCafeServer' -ErrorAction Stop
    (Get-Service -Name 'GamingCafeServer').WaitForStatus('Running', [TimeSpan]::FromSeconds(60))
    $baseUri = "https://$ServerHttpsHost`:$ServerPort"
    $health = Invoke-WebRequest -Uri "$baseUri/api/health" -UseBasicParsing -TimeoutSec 30
    $ready = Invoke-WebRequest -Uri "$baseUri/api/health/ready" -UseBasicParsing -TimeoutSec 30
    $admin = Invoke-WebRequest -Uri "$baseUri/" -UseBasicParsing -TimeoutSec 30
    if ($health.StatusCode -ne 200 -or $ready.StatusCode -ne 200) { throw "API health/readiness did not return HTTP 200 (health=$($health.StatusCode), ready=$($ready.StatusCode))." }
    if ($admin.StatusCode -ne 200 -or $admin.Content -notmatch 'id="root"') { throw 'Production Admin frontend did not return the expected application shell.' }
    if (-not (Get-NetTCPConnection -State Listen -LocalPort $ServerPort -ErrorAction SilentlyContinue)) { throw "GamingCafeServer is not listening on HTTPS port $ServerPort." }
    Write-Host "[OK] GamingCafeServer, HTTPS health/readiness, and the production Admin frontend are verified at $baseUri" -ForegroundColor Green
    Write-Host "[COMPLETE] PC 1 deployment completed. Preserved backups: $backupFile; config rollback backup: $($script:RunBackupDirectory)" -ForegroundColor Green
}
catch {
    $failure = $_
    Write-Error "PC 1 deployment stopped: $($failure.Exception.Message)"
    Rollback-NewServerInstall
    if (-not $script:OperationalMigrationStarted) { Restore-PostgresConfiguration }
    else {
        Write-Warning 'An operational migration was started. PostgreSQL configuration/service cleanup was attempted as applicable, but the operational database was NOT automatically restored. Use the verified pre-migration backup only after explicit operator approval.'
    }
    exit 1
}
finally {
    Remove-Item Env:GAMINGCAFE_MIGRATIONS_CONNECTION -ErrorAction SilentlyContinue
    Remove-Item Env:GAMINGCAFE_EXPECTED_MIGRATION_DATABASE -ErrorAction SilentlyContinue
    Remove-Item Env:GAMINGCAFE_ISOLATED_TARGET_ONLY -ErrorAction SilentlyContinue
    Remove-Variable maintenancePassword,applicationPassword,rehearsalConnection,operationalConnection -ErrorAction SilentlyContinue
    if ($script:TranscriptStarted) { Stop-Transcript | Out-Null }
}
