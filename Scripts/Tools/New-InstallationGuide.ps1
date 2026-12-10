[CmdletBinding()]
param(
    [string]$OutputPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem

if ([string]::IsNullOrWhiteSpace($OutputPath)) {
    $OutputPath = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'Documentation\Project\Gaming_Cafe_System_Installation_and_Execution_Guide.docx'
}

function Escape-Xml([string]$Value) { [Security.SecurityElement]::Escape($Value) }

$body = New-Object System.Collections.Generic.List[string]
function Add-Paragraph([string]$Text, [string]$Style = 'Body', [string]$Alignment = 'left') {
    $sizes = @{ Title = 36; Subtitle = 24; H1 = 30; H2 = 24; H3 = 20; Body = 22; Small = 18; Code = 18 }
    $bold = if ($Style -in @('Title', 'H1', 'H2', 'H3')) { '<w:b/>' } else { '' }
    $align = @{ left = 'left'; center = 'center'; right = 'right' }[$Alignment]
    $space = if ($Style -in @('H1', 'H2', 'H3')) { '<w:spacing w:before="180" w:after="100"/>' } else { '<w:spacing w:after="100" w:line="264" w:lineRule="auto"/>' }
    $safe = Escape-Xml $Text
    $body.Add("<w:p><w:pPr><w:jc w:val=`"$align`"/>$space</w:pPr><w:r><w:rPr><w:rFonts w:ascii=`"Times New Roman`" w:hAnsi=`"Times New Roman`"/><w:sz w:val=`"$($sizes[$Style])`"/>$bold</w:rPr><w:t xml:space=`"preserve`">$safe</w:t></w:r></w:p>")
}
function Add-Code([string]$Text) {
    $runs = ($Text -split "`r?`n" | ForEach-Object { '<w:r><w:rPr><w:rFonts w:ascii="Consolas" w:hAnsi="Consolas"/><w:sz w:val="18"/></w:rPr><w:t xml:space="preserve">' + (Escape-Xml $_) + '</w:t></w:r><w:br/>' }) -join ''
    $body.Add("<w:p><w:pPr><w:shd w:val=`"clear`" w:fill=`"F2F2F2`"/><w:spacing w:after=`"120`"/></w:pPr>$runs</w:p>")
}
function Add-Table([string[]]$Headers, [object[][]]$Rows) {
    $grid = ($Headers | ForEach-Object { '<w:gridCol w:w="' + [int](9000 / $Headers.Count) + '"/>' }) -join ''
    $makeRow = {
        param([object[]]$Cells, [bool]$Header)
        $shade = if ($Header) { '1F4E78' } else { 'FFFFFF' }
        $color = if ($Header) { 'FFFFFF' } else { '000000' }
        $weight = if ($Header) { '<w:b/>' } else { '' }
        $xml = foreach ($cell in $Cells) {
            $value = Escape-Xml ([string]$cell)
            "<w:tc><w:tcPr><w:shd w:val=`"clear`" w:fill=`"$shade`"/><w:tcW w:w=`"$([int](9000 / $Headers.Count))`" w:type=`"dxa`"/></w:tcPr><w:p><w:pPr><w:spacing w:after=`"60`"/></w:pPr><w:r><w:rPr><w:rFonts w:ascii=`"Times New Roman`" w:hAnsi=`"Times New Roman`"/><w:color w:val=`"$color`"/><w:sz w:val=`"18`"/>$weight</w:rPr><w:t xml:space=`"preserve`">$value</w:t></w:r></w:p></w:tc>"
        }
        '<w:tr>' + ($xml -join '') + '</w:tr>'
    }
    $rowsXml = & $makeRow $Headers $true
    foreach ($row in $Rows) { $rowsXml += & $makeRow $row $false }
    $body.Add("<w:tbl><w:tblPr><w:tblW w:w=`"9000`" w:type=`"dxa`"/><w:tblBorders><w:top w:val=`"single`" w:sz=`"4`" w:color=`"D9D9D9`"/><w:left w:val=`"single`" w:sz=`"4`" w:color=`"D9D9D9`"/><w:bottom w:val=`"single`" w:sz=`"4`" w:color=`"D9D9D9`"/><w:right w:val=`"single`" w:sz=`"4`" w:color=`"D9D9D9`"/><w:insideH w:val=`"single`" w:sz=`"4`" w:color=`"D9D9D9`"/><w:insideV w:val=`"single`" w:sz=`"4`" w:color=`"D9D9D9`"/></w:tblBorders></w:tblPr><w:tblGrid>$grid</w:tblGrid>$rowsXml</w:tbl>")
}
function Add-PageBreak { $body.Add('<w:p><w:r><w:br w:type="page"/></w:r></w:p>') }

Add-Paragraph 'Gaming Cafe Management System' 'Title' 'center'
Add-Paragraph 'Installation and Execution Guide' 'Subtitle' 'center'
Add-Paragraph 'Version 1.0, 2 December 2026' 'Body' 'center'
Add-Paragraph 'Operational manual for a single-server, two-PC LAN deployment' 'Body' 'center'
Add-Paragraph 'Release status: source changes are complete for the documented scope, but production acceptance remains blocked until the .NET 10 build, isolated PostgreSQL migration, trusted TLS/WSS test, and physical two-PC checklist are completed.' 'Small' 'center'
Add-PageBreak

Add-Paragraph 'Contents' 'H1'
foreach ($entry in @('1. Project overview','2. Prerequisites','3. PC 1 server installation','4. LAN IP and TLS configuration','5. PC 2 client installation','6. Device registration and approval','7. Heartbeat and device monitoring','8. Running the system','9. Firewall and network troubleshooting','10. Production operations','11. Two-PC acceptance testing','12. Development and production modes')) { Add-Paragraph $entry 'Body' }

Add-Paragraph '1. Project overview' 'H1'
Add-Paragraph 'The system uses one Windows server (PC 1) and one or more Windows gaming stations (PC 2). The ASP.NET Core API hosts the production Admin Dashboard, persists operational data in PostgreSQL, and provides authenticated SignalR communication over WebSockets. The Windows Client Agent owns device registration, protected identity, authentication, heartbeats, command handling, and the Lock Screen companion.' 'Body'
Add-Paragraph 'Architecture diagram' 'H2'
Add-Code @'
PC 1, Server
Admin browser ─ HTTPS ─> GamingCafe.Api plus hosted Admin Dashboard
                              │ EF Core over PostgreSQL TLS VerifyFull
                              v
                         PostgreSQL database
                              ^
PC 2, Gaming PC              │ HTTPS and authenticated WSS /hubs/agent
Client Agent ─ DPAPI identity, challenge response, heartbeat, commands
                              │ Named-pipe IPC
                              v
                         Lock Screen companion
'@
Add-Table @('Component','Responsibility') @(
    @('GamingCafe.Api','HTTPS API, device enrollment, approval, JWT issuance, SignalR hub, health/readiness, background timeout processing.'),
    @('Admin Dashboard','Same-origin HTTPS dashboard for login, approval, sessions, billing, reports, and monitoring.'),
    @('Client Agent','Windows service with DPAPI-protected identity; registers, authenticates, maintains WSS, heartbeats and command execution.'),
    @('Lock Screen','Interactive companion controlled by the Agent through local named-pipe IPC.'),
    @('PostgreSQL','Authoritative data and persisted last-seen heartbeat presence; the temporary SignalR cache is not presence authority.')
)

Add-Paragraph '2. Prerequisites' 'H1'
Add-Table @('Environment','Requirement') @(
    @('Production PC 1','Supported Windows installation, administrator console, .NET runtime included in the self-contained package, PostgreSQL with TLS, a stable LAN address/DNS name, and a certificate trusted by clients.'),
    @('Production PC 2','Supported Windows installation, local administrator to install the service, access to PC 1 on the configured TCP port, and trust for the public server certificate.'),
    @('Build host','Windows, .NET 10 SDK, Node/npm, and project dependencies. This workspace lacks the .NET SDK, so it cannot create a new executable release.'),
    @('Database','Dedicated, backed-up PostgreSQL target using SSL Mode=VerifyFull and a root certificate. Never use the development database.'),
    @('Network','Private/Domain LAN profile. Only the API/SignalR HTTPS TCP port is opened inbound on PC 1. PostgreSQL remains non-public.')
)

Add-Paragraph '3. PC 1 server installation' 'H1'
Add-Paragraph 'Extract the Server directory from a checksum-verified release to a protected local folder, then open an elevated PowerShell session in that directory.' 'Body'
Add-Code @'
$connection = 'Host=<db-host>;Port=5432;Database=<new-db>;Username=<app-user>;Password=<secret>;SSL Mode=VerifyFull;Root Certificate=C:\Secure\postgres-root.crt'
.\Scripts\Apply-Migrations.ps1 -ConnectionString $connection
.\Scripts\Configure-LanTls.ps1 -ServerIp <PC1 IPv4> -ServerHostname <DNS name>
.\Scripts\Install-Server.ps1 -DbHost <db-host> -DbName <new-db> -DbUser <app-user> -ServerPort 5022 -CertificateThumbprint <thumbprint>
.\GamingCafe.Api.exe --provision-first-admin
.\Scripts\Start-Server.ps1 -Foreground
'@
Add-Paragraph 'The migration script is explicit and the API never migrates a production database at startup. The first-admin command must be run at the physical PC 1 console as an administrator. It asks for a username and a confirmed password of at least 12 characters, creates a BCrypt hash, and permanently closes bootstrap after success.' 'Body'
Add-Paragraph 'Check health and readiness from a trusted machine:' 'H2'
Add-Code @'
Invoke-WebRequest https://<DNS name>:5022/api/health
Invoke-WebRequest https://<DNS name>:5022/api/health/ready
'@
Add-Paragraph 'Expected results are a healthy database response and HTTP 200 with status Ready. Readiness fails when PostgreSQL is unavailable, migrations are pending, the provider is wrong, or required schema objects are absent.' 'Body'

Add-Paragraph '4. LAN IP and TLS configuration' 'H1'
Add-Code 'ipconfig'
Add-Paragraph 'Find the IPv4 address on the active Ethernet or Wi-Fi adapter. Reserve that address in the router DHCP configuration using PC 1’s adapter MAC address. Use an internal DNS name that resolves to the reserved address. No public IP or router port-forwarding is required.' 'Body'
Add-Table @('Location','Property','Purpose') @(
    @('Server\appsettings.json','Kestrel:Endpoints:Https:Url','Generated by Install-Server.ps1 as https://0.0.0.0:<ServerPort>.'),
    @('Server\Configuration\appsettings.template.json','Kestrel endpoint and placeholders','Reference template only; do not put production secrets into source control.'),
    @('%ProgramData%\GamingCafe\agent_config.json','ServerHost and ServerPort','Active Agent connection configuration; installer creates it.'),
    @('Client\Configuration\agent_config.template.json','ServerHost, ServerPort, UseHttps, DisplayName','Packaged example. Use a DNS name or IP present in the server certificate SAN.')
)
Add-Paragraph 'The certificate script creates a LocalMachine server-auth certificate with both the DNS name and LAN IP in SAN and exports only gcms-lan-server.cer. Import that public certificate into Local Computer / Trusted Root Certification Authorities on PC 2. Never copy a private key to PC 2 and never disable certificate validation.' 'Body'

Add-Paragraph '5. PC 2 client installation' 'H1'
Add-Paragraph 'Copy the entire Client release directory to PC 2. First import PC 1’s public certificate, then run the following elevated PowerShell command from Client:' 'Body'
Add-Code '.\Scripts\Install-ClientSuite.ps1 -ServerHost <DNS name or SAN IP> -ServerPort 5022'
Add-Paragraph 'The service is GamingCafeClientAgent. It is configured for automatic start and recovery. Logs are in %ProgramData%\GamingCafe\logs. The active configuration supports ServerHost, ServerPort, UseHttps, DisplayName, HeartbeatIntervalSeconds and TokenRefreshMarginSeconds. UseHttps must be true.' 'Body'
Add-Paragraph 'The Agent stores its persistent device identity in DPAPI-protected %ProgramData%\GamingCafe\identity.bin. Do not delete or copy this file between PCs; deleting it requires an administrator-controlled re-enrollment.' 'Body'

Add-Paragraph '6. Device registration and approval' 'H1'
Add-Paragraph 'Lifecycle: UNREGISTERED → REGISTRATION_PENDING → APPROVED → AUTHENTICATED → ONLINE.' 'Body'
Add-Paragraph 'On first start, the Agent generates one protected identity and a certificate thumbprint, registers its device metadata, and waits in Pending state. In the dashboard, an ADMIN or SUPER_ADMIN must inspect the device code, display name, hostname and thumbprint before approving or rejecting it. Approval activates the credential. The Agent then obtains a server challenge, signs it with its private key, exchanges the one-time challenge for a short-lived device JWT, and opens authenticated WSS at /hubs/agent.' 'Body'
Add-Paragraph 'Only approved, active, unexpired credentials can request challenges, authenticate, connect to the hub, send heartbeats or acknowledge commands. Revocation rejects future authentication and asks current local hub connections to close.' 'Body'

Add-Paragraph '7. Heartbeat and device monitoring' 'H1'
Add-Paragraph 'The Agent sends a sequence-numbered heartbeat every HeartbeatIntervalSeconds (default 5 seconds with jitter). The server records agent version, last-seen time, source IP, device operational telemetry, and network interfaces. The persisted last-seen timestamp is authoritative for online/offline; a SignalR disconnect alone does not mark the device offline.' 'Body'
Add-Paragraph 'Set heartbeat_timeout_seconds through the authenticated settings API/UI to an integer from 10 through 3600. The default is 15 seconds when no valid setting is present. The dashboard exposes name, ID, registration/approval status, online state, last seen, agent version, and connection-related status.' 'Body'
Add-Paragraph 'A server restart clears only its temporary connection map. The Agent uses bounded reconnect retries, reauthenticates as tokens approach expiry, reconnects its WSS hub, and resumes heartbeats. Live WSS recovery remains to be physically verified.' 'Body'

Add-Paragraph '8. Running the system' 'H1'
Add-Table @('Operation','Command or location') @(
    @('Start server foreground','.\Scripts\Start-Server.ps1 -Foreground'),
    @('Start server background','.\Scripts\Start-Server.ps1'),
    @('Stop server','.\Scripts\Stop-Server.ps1'),
    @('Server logs','Server\logs\server-<date>.log'),
    @('Start Agent','Start-Service GamingCafeClientAgent'),
    @('Stop Agent','Stop-Service GamingCafeClientAgent'),
    @('Restart Agent','Restart-Service GamingCafeClientAgent'),
    @('Agent logs','%ProgramData%\GamingCafe\logs\agent-<date>.log'),
    @('Dashboard','https://<DNS name>:<ServerPort>/')
)
Add-Paragraph 'The Lock Screen is launched and supervised by the Agent in the active interactive session. Verify it after service start and examine Agent logs if IPC or companion launch fails. Do not weaken Windows security or replace this with remote shell execution.' 'Body'

Add-Paragraph '9. Firewall and network troubleshooting' 'H1'
Add-Code 'Test-NetConnection <PC1 IPv4> -Port 5022'
Add-Table @('Symptom','Check') @(
    @('Connection refused','Confirm the server is running, configured port matches, and Kestrel listens on https://0.0.0.0:<port>.'),
    @('Connection timeout','Confirm same LAN/VLAN routing and the Private/Domain firewall rule on PC 1.'),
    @('Certificate error','Use the exact certificate SAN DNS/IP. Confirm PC 2 trusted the public certificate in Local Computer root.'),
    @('Pending device','Verify the registration identity in the dashboard, then approve as ADMIN or SUPER_ADMIN.'),
    @('Authentication or WSS failure','Check Agent/server logs for challenge/login, expiry, revocation, and /hubs/agent connection evidence.'),
    @('Unexpected Offline','Check LastSeenAt, heartbeat timeout setting, PC 2 network, Agent service, and WSS reconnection log.')
)

Add-Paragraph '10. Production operations' 'H1'
Add-Paragraph 'After reboot, the Agent Windows service is configured to start automatically and recover after failures. Start the server using the released scripts or an approved service wrapper; this release does not claim a server Windows service installer. Back up PostgreSQL before migration or upgrade, test restoration into an isolated database, and retain database and server-certificate recovery material securely. Renew the server certificate before expiry, distribute its public replacement certificate to PC 2, and verify the SAN hostname before changing Agents. For upgrades, stop the server, back up, apply reviewed migration bundle, deploy a new checksum-verified release, and test readiness before restoring client traffic.' 'Body'

Add-Paragraph '11. Two-PC acceptance testing' 'H1'
foreach ($item in @('Start PC 1 server; verify health and readiness.', 'Open dashboard and sign in with the locally provisioned administrator.', 'Start PC 2 Agent and confirm Pending Approval.', 'Approve the exact PC 2 identity.', 'Capture successful challenge/login and actual WSS connection.', 'Confirm Online state and changing LastSeenAt.', 'Disconnect PC 2 beyond heartbeat timeout and verify Offline.', 'Reconnect PC 2 and verify authenticated recovery/Online.', 'Restart PC 1 and verify PC 2 reconnects.', 'Revoke PC 2 and verify authentication is rejected.')) { Add-Paragraph "[ ] $item" 'Body' }
Add-Paragraph 'At the time of this document, physical acceptance is NOT VERIFIED. A local simulator or successful SignalR negotiation is not proof of two-PC WSS operation.' 'Body'

Add-Paragraph '12. Development and production modes' 'H1'
Add-Table @('Mode','Configuration and rule') @(
    @('Development','Use source launch profiles, development CORS/proxy settings, and explicitly isolated development data. Development localhost settings must not be copied into a release.'),
    @('Production','Use self-contained published executables, generated Server\appsettings.json, %ProgramData%\GamingCafe\agent_config.json, HTTPS, a trusted certificate, and PostgreSQL VerifyFull.'),
    @('Build','Run Deployment\Scripts\Build-ProductionRelease.ps1 on a host with .NET 10 SDK. It creates a unique release folder, includes the migration bundle and templates, excludes the known development seed/settings, and produces verified SHA256SUMS.txt.')
)
Add-Paragraph 'Document limitations' 'H2'
Add-Paragraph 'This guide is based on the repository source and deployment scripts current on 2 December 2026. The current workspace could not run .NET compilation, migrations, executable startup, certificate trust validation, actual WebSocket testing, or physical two-PC testing. Treat those items as release gates, not completed evidence.' 'Body'

$section = '<w:sectPr><w:headerReference w:type="default" r:id="rId1"/><w:footerReference w:type="default" r:id="rId2"/><w:pgSz w:w="12240" w:h="15840"/><w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440" w:header="720" w:footer="720" w:gutter="0"/></w:sectPr>'
$documentXml = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><w:body>' + ($body -join '') + $section + '</w:body></w:document>'
$stylesXml = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:docDefaults><w:rPrDefault><w:rPr><w:rFonts w:ascii="Times New Roman" w:hAnsi="Times New Roman"/><w:sz w:val="22"/></w:rPr></w:rPrDefault></w:docDefaults></w:styles>'
$headerXml = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:hdr xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:p><w:pPr><w:jc w:val="right"/></w:pPr><w:r><w:rPr><w:rFonts w:ascii="Times New Roman"/><w:sz w:val="18"/></w:rPr><w:t>Gaming Cafe Management System</w:t></w:r></w:p></w:hdr>'
$footerXml = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:ftr xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:p><w:pPr><w:jc w:val="center"/></w:pPr><w:r><w:rPr><w:rFonts w:ascii="Times New Roman"/><w:sz w:val="18"/></w:rPr><w:t>Installation and Execution Guide, Page </w:t></w:r><w:fldSimple w:instr="PAGE"/></w:p></w:ftr>'
$contentTypes = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/><Override PartName="/word/header1.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml"/><Override PartName="/word/footer1.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml"/><Override PartName="/docProps/core.xml" ContentType="application/vnd.openxmlformats-package.core-properties+xml"/><Override PartName="/docProps/app.xml" ContentType="application/vnd.openxmlformats-officedocument.extended-properties+xml"/></Types>'
$rootRels = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/package/2006/relationships/metadata/core-properties" Target="docProps/core.xml"/><Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/extended-properties" Target="docProps/app.xml"/></Relationships>'
$docRels = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/header" Target="header1.xml"/><Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer" Target="footer1.xml"/><Relationship Id="rId3" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>'
$core = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><cp:coreProperties xmlns:cp="http://schemas.openxmlformats.org/package/2006/metadata/core-properties" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:dcterms="http://purl.org/dc/terms/" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><dc:title>Gaming Cafe System Installation and Execution Guide</dc:title><dc:creator>Gaming Cafe Management System</dc:creator><dcterms:created xsi:type="dcterms:W3CDTF">2026-12-02T00:00:00Z</dcterms:created></cp:coreProperties>'
$app = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Properties xmlns="http://schemas.openxmlformats.org/officeDocument/2006/extended-properties"><Application>Gaming Cafe Management System</Application></Properties>'

$temporary = Join-Path ([IO.Path]::GetTempPath()) ('gcms-docx-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path "$temporary\_rels", "$temporary\word\_rels", "$temporary\docProps" -Force | Out-Null
[IO.File]::WriteAllText("$temporary\[Content_Types].xml", $contentTypes, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$temporary\_rels\.rels", $rootRels, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$temporary\word\document.xml", $documentXml, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$temporary\word\styles.xml", $stylesXml, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$temporary\word\header1.xml", $headerXml, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$temporary\word\footer1.xml", $footerXml, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$temporary\word\_rels\document.xml.rels", $docRels, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$temporary\docProps\core.xml", $core, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText("$temporary\docProps\app.xml", $app, [Text.UTF8Encoding]::new($false))

try {
    $outputDirectory = Split-Path -Parent $OutputPath
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
    if (Test-Path -LiteralPath $OutputPath) { Remove-Item -LiteralPath $OutputPath -Force }
    [IO.Compression.ZipFile]::CreateFromDirectory($temporary, $OutputPath, [IO.Compression.CompressionLevel]::Optimal, $false)
}
finally { Remove-Item -LiteralPath $temporary -Recurse -Force }

Write-Host "Created $OutputPath"
