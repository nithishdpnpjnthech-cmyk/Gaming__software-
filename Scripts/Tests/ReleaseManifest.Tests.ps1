# Release manifest and release classification (no build needed).
#
# Build-ProductionRelease.ps1 writes RELEASE-MANIFEST.json through New-ReleaseManifest. A full release build takes minutes and aborts
# the whole run when the manifest is wrong, so this exercises the function on a small stand-in package and checks the pieces that have
# to agree with each other: the heading RELEASE_STATUS.md carries, the gate in Complete-Pc1Deployment.ps1 that looks for that heading
# (renaming one without the other would silently switch the acceptance confirmation off), the release-label validation, and the
# content check that every shipped file, the manifest included, has to pass.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$deploy = Join-Path $repoRoot 'Scripts\Deployment\Scripts'
. (Join-Path $deploy 'ReleasePreflight.ps1')

function Assert-True([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "FAILED: $Name" }
    Write-Host "PASS $Name"
}

$temp = Join-Path ([IO.Path]::GetTempPath()) ('gcms_manifest_' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
try {
    $root = Join-Path $temp 'release'

    function New-StandIn([string]$Relative, [string]$Text) {
        $path = Join-Path $root ($Relative.Replace('/', '\'))
        New-Item -ItemType Directory -Path (Split-Path -Parent $path) -Force | Out-Null
        [IO.File]::WriteAllText($path, $Text, [Text.UTF8Encoding]::new($false))
    }
    function Get-ManifestJson([object[]]$Signatures, [string]$SigningMode = 'None') {
        $source = [ordered]@{ baseCommit = ('ab' * 20); hasUncommittedChanges = $true; workingTreeSha256 = ('CD' * 32); fingerprintScope = 'test scope' }
        $manifest = New-ReleaseManifest -Root $root -Source $source -SignatureResults $Signatures -MigrationOrder @('m1', 'm2') -ReleaseLabel '9.9.9-test' `
            -Tools ([ordered]@{ dotnetSdk = '10.0.0' }) -SigningMode $SigningMode
        return ($manifest | ConvertTo-Json -Depth 8)
    }

    $componentPaths = @('Server/GamingCafe.Api.exe', 'Server/GamingCafe.Api.dll', 'Server/GamingCafe.Migrations.exe', 'Server/CertificateManager/GCMS-Server-Certificate-Manager.exe',
        'Client/Agent/GamingCafe.ClientAgent.exe', 'Client/LockScreen/GamingCafe.LockScreen.exe', 'Client/LockScreen/GamingCafe.LockScreen.dll',
        'Client/GamingCafe.ClientSetup.exe')
    foreach ($component in $componentPaths) { New-StandIn $component "stand-in for $component" }
    # One real executable, so the version information in the manifest comes from a real PE file.
    $apiExe = Join-Path $root 'Server\GamingCafe.Api.exe'
    Copy-Item -LiteralPath (Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe') -Destination $apiExe -Force
    New-StandIn 'Server/wwwroot/index.html' '<html></html>'
    New-StandIn 'Server/wwwroot/assets/app.js' 'console.log(1)'
    # NTFS lists names case-insensitively (a, app, B); an ordinal sort puts B first. The digest must not depend on the listing order.
    New-StandIn 'Server/wwwroot/assets/a.js' 'console.log(3)'
    New-StandIn 'Server/wwwroot/assets/B.js' 'console.log(4)'
    New-StandIn 'Server/Database/Scripts/01_a.sql' 'select 1;'
    New-StandIn 'Server/Database/Scripts/maintenance/b.sql' 'select 2;'
    New-StandIn 'Server/Database/Scripts/README.md' 'not a database script'
    New-StandIn 'Client/Scripts/Install-ClientSuite.ps1' 'Write-Host 1'
    New-StandIn 'Client/Scripts/Apply-LockScreenHardening.ps1' 'Write-Host 2'
    New-StandIn 'Server/Scripts/Install-Server.ps1' 'Write-Host 3'
    New-StandIn 'Server/CertificateManager/Scripts/Invoke-GcmsServerCertificateManager.ps1' 'Write-Host 4'

    # --- 1. What the manifest says --------------------------------------------------------------------------------------
    $signatures = @(Test-ReleaseAuthenticodeSignature -Root $root)
    $json = Get-ManifestJson $signatures
    $manifest = $json | ConvertFrom-Json
    Assert-True ($manifest.schema -eq 1 -and $manifest.releaseLabel -eq '9.9.9-test') 'the manifest carries its schema version and the release label'
    Assert-True ($manifest.classification -ceq 'unsigned internal testing candidate') 'a package with unsigned artifacts is classified as an unsigned internal testing candidate'
    Assert-True ($manifest.unsignedArtifactCount -ge 1) 'the number of unsigned artifacts is recorded'
    Assert-True ($manifest.physicalAcceptance -like 'PENDING*') 'physical acceptance is recorded as PENDING'
    Assert-True ($manifest.source.baseCommit -eq ('ab' * 20) -and $manifest.source.hasUncommittedChanges -eq $true -and $manifest.source.workingTreeSha256 -eq ('CD' * 32) -and $manifest.source.fingerprintScope -eq 'test scope') `
        'the source commit and the working-tree provenance are carried through unchanged'
    Assert-True ($manifest.tools.dotnetSdk -eq '10.0.0') 'tool versions are carried through'

    Assert-True (@($manifest.components).Count -eq $componentPaths.Count) "all $($componentPaths.Count) key components are listed (Backend, migrations, Agent, Lock Screen and Recovery Center, single Client setup entry point)"
    foreach ($component in @($manifest.components)) {
        $file = Join-Path $root ($component.path.Replace('/', '\'))
        $same = ($component.sha256 -ceq (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash) -and ($component.sizeBytes -eq (Get-Item -LiteralPath $file).Length)
        Assert-True $same "$($component.path): SHA-256 and size match the file on disk"
    }
    $api = @($manifest.components | Where-Object { $_.path -eq 'Server/GamingCafe.Api.exe' })[0]
    $realVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo($apiExe)
    Assert-True ($api.fileVersion -and $api.fileVersion -eq $realVersion.FileVersion -and $api.productVersion -eq $realVersion.ProductVersion) 'file and product version come from the binary itself'
    $statusNames = [Enum]::GetNames([System.Management.Automation.SignatureStatus])
    Assert-True (@($manifest.components | Where-Object { $statusNames -cnotcontains $_.authenticode.status }).Count -eq 0) 'every component has a real Authenticode status (the .dll files, which the release-wide scan skips, are inspected directly)'
    $standIns = @($manifest.components | Where-Object { $_.path -ne 'Server/GamingCafe.Api.exe' })
    Assert-True (@($standIns | Where-Object { $_.authenticode.status -eq 'Valid' }).Count -eq 0) 'files that are not signed are never reported as Valid'

    Assert-True ($manifest.adminDashboard.fileCount -eq 4 -and $manifest.adminDashboard.indexHtmlSha256 -ceq (Get-FileHash -LiteralPath (Join-Path $root 'Server\wwwroot\index.html') -Algorithm SHA256).Hash) 'the Admin dashboard build is recorded (file count and index.html digest)'
    Assert-True ($manifest.database.scriptCount -eq 2) 'the database digest covers the .sql scripts, including maintenance scripts, and not the README'
    Assert-True ((@($manifest.database.migrationOrder) -join ',') -ceq 'm1,m2') 'the migration order is carried through in order'
    Assert-True (@($manifest.deploymentScripts).Count -eq 4 -and (@($manifest.deploymentScripts | ForEach-Object { $_.path }) -join ',') -ceq 'Client/Scripts/Apply-LockScreenHardening.ps1,Client/Scripts/Install-ClientSuite.ps1,Server/Scripts/Install-Server.ps1,Server/CertificateManager/Scripts/Invoke-GcmsServerCertificateManager.ps1') `
        'every client and server deployment script is listed with its digest'

    $expected = New-Object 'System.Collections.Generic.List[string]'
    $dashboardRoot = Join-Path $root 'Server\wwwroot'
    foreach ($file in Get-ChildItem -LiteralPath $dashboardRoot -Recurse -File) {
        $expected.Add($file.FullName.Substring($dashboardRoot.Length + 1).Replace('\', '/') + [char]0 + (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)
    }
    $expected.Sort([StringComparer]::Ordinal)
    $hasher = [Security.Cryptography.SHA256]::Create()
    $expectedDigest = [BitConverter]::ToString($hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes(($expected -join [string][char]0)))).Replace('-', '')
    $hasher.Dispose()
    Assert-True ($manifest.adminDashboard.aggregateSha256 -ceq $expectedDigest) 'the dashboard digest is the SHA-256 of the ordinal-sorted list of relative path and file hash'

    # --- 2. The digests really depend on the content and on the names ---------------------------------------------------
    $again = (Get-ManifestJson $signatures) | ConvertFrom-Json
    Assert-True ($again.adminDashboard.aggregateSha256 -ceq $manifest.adminDashboard.aggregateSha256 -and $again.database.aggregateSha256 -ceq $manifest.database.aggregateSha256) 'the digests are stable for an unchanged package'
    $asset = Join-Path $root 'Server\wwwroot\assets\app.js'
    [IO.File]::WriteAllText($asset, 'console.log(2)')
    $changed = (Get-ManifestJson $signatures) | ConvertFrom-Json
    Assert-True ($changed.adminDashboard.aggregateSha256 -cne $manifest.adminDashboard.aggregateSha256 -and $changed.adminDashboard.indexHtmlSha256 -ceq $manifest.adminDashboard.indexHtmlSha256) 'changing one dashboard asset changes the aggregate digest'
    [IO.File]::WriteAllText($asset, 'console.log(1)')
    Rename-Item -LiteralPath $asset -NewName 'renamed.js'
    $renamed = (Get-ManifestJson $signatures) | ConvertFrom-Json
    Assert-True ($renamed.adminDashboard.aggregateSha256 -cne $manifest.adminDashboard.aggregateSha256) 'renaming a dashboard asset (same bytes) also changes the aggregate digest'
    Rename-Item -LiteralPath (Join-Path $root 'Server\wwwroot\assets\renamed.js') -NewName 'app.js'
    $sql = Join-Path $root 'Server\Database\Scripts\maintenance\b.sql'
    [IO.File]::WriteAllText($sql, 'select 3;')
    $sqlChanged = (Get-ManifestJson $signatures) | ConvertFrom-Json
    Assert-True ($sqlChanged.database.aggregateSha256 -cne $manifest.database.aggregateSha256) 'changing a database script changes the database digest'
    [IO.File]::WriteAllText($sql, 'select 2;')

    # --- 3. What it must not do -----------------------------------------------------------------------------------------
    $missing = Join-Path $root 'Server\GamingCafe.Migrations.exe'
    $kept = [IO.File]::ReadAllBytes($missing)
    Remove-Item -LiteralPath $missing
    $message = $null
    try { [void](Get-ManifestJson $signatures) } catch { $message = $_.Exception.Message }
    [IO.File]::WriteAllBytes($missing, $kept)
    Assert-True ($message -and $message -match 'GamingCafe\.Migrations\.exe') 'a missing component stops the build instead of producing a partial manifest'

    Assert-True (-not $json.Contains($temp) -and -not $json.Contains($temp.Replace('\', '\\'))) 'the manifest holds no absolute paths (neither as written nor JSON-escaped)'
    if ($env:USERNAME -and $env:USERNAME.Length -ge 4) { Assert-True ($json.IndexOf($env:USERNAME, [StringComparison]::OrdinalIgnoreCase) -lt 0) 'the manifest does not contain the build account name' }
    Assert-True ($json -cnotmatch '(?i)localhost|127\.0\.0\.1|password|secret|connection') 'the manifest contains no loopback address, credential or connection-string wording'

    # --- 4. The release content check scans the manifest like any other file ----------------------------------------------
    [IO.File]::WriteAllText((Join-Path $root 'RELEASE-MANIFEST.json'), $json, [Text.UTF8Encoding]::new($false))
    $contentError = $null
    try { Assert-ReleaseContent -Root $root } catch { $contentError = $_.Exception.Message }
    Assert-True ($null -eq $contentError) ('the content check accepts the manifest' + $(if ($contentError) { ": $contentError" } else { '' }))
    [IO.File]::WriteAllText((Join-Path $root 'RELEASE-MANIFEST.json'), '{ "schema": 1, "endpoint": "https://localhost:5000" }', [Text.UTF8Encoding]::new($false))
    $negative = $null
    try { Assert-ReleaseContent -Root $root } catch { $negative = $_.Exception.Message }
    Assert-True ($negative -and $negative -match 'RELEASE-MANIFEST\.json') 'control: the content check does reject a manifest that names a loopback endpoint, so the pass above is meaningful'
    Remove-Item -LiteralPath (Join-Path $root 'RELEASE-MANIFEST.json')

    # --- 5. Signed classification ---------------------------------------------------------------------------------------
    $allValid = @($signatures | ForEach-Object { [pscustomobject]@{ RelativePath = $_.RelativePath; Status = 'Valid'; Signer = 'CN=Test Signer' } })
    $signed = (Get-ManifestJson $allValid) | ConvertFrom-Json
    Assert-True ($signed.classification -ceq 'signed release candidate' -and $signed.unsignedArtifactCount -eq 0) 'a package whose executables and scripts all validate is classified as a signed release candidate'
    $setup = @($signed.components | Where-Object { $_.path -eq 'Client/GamingCafe.ClientSetup.exe' })[0]
    Assert-True ($setup.authenticode.status -eq 'Valid' -and $setup.authenticode.signer -eq 'CN=Test Signer') 'a component takes its Authenticode status and signer from the release-wide inspection'
    Assert-True ((@($signed.componentsNotValidlySigned) -join ',') -ceq 'Server/GamingCafe.Api.dll,Client/LockScreen/GamingCafe.LockScreen.dll') 'components the release-wide scan does not cover (the .dll files) are listed when they are not validly signed'
    $incompleteInternal = (Get-ManifestJson $allValid 'Internal') | ConvertFrom-Json
    Assert-True ($incompleteInternal.classification -ceq 'unsigned internal testing candidate') 'missing DLL signatures cannot be classified as internally signed'
    $allOwnedValid = $allValid + @(
        [pscustomobject]@{ RelativePath = 'Server/GamingCafe.Api.dll'; Status = 'Valid'; Signer = 'CN=Test Signer' },
        [pscustomobject]@{ RelativePath = 'Client/LockScreen/GamingCafe.LockScreen.dll'; Status = 'Valid'; Signer = 'CN=Test Signer' }
    )
    $internal = (Get-ManifestJson $allOwnedValid 'Internal') | ConvertFrom-Json
    Assert-True ($internal.classification -ceq 'internally signed testing candidate') 'internal signing is never called publicly trusted'
    $commercial = (Get-ManifestJson $allOwnedValid 'Commercial') | ConvertFrom-Json
    Assert-True ($commercial.classification -ceq 'signed release candidate; public trust not independently verified') 'commercial mode alone does not prove public trust'
}
finally { Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue }

# --- 6. The classification, the acceptance gate and the label stay in step ---------------------------------------------------
$buildText = [IO.File]::ReadAllText((Join-Path $deploy 'Build-ProductionRelease.ps1'))
$pc1Text = [IO.File]::ReadAllText((Join-Path $deploy 'Complete-Pc1Deployment.ps1'))
$heading = [regex]::Match($buildText, '(?m)^# (UNSIGNED [A-Z ]+ CANDIDATE) - NOT APPROVED FOR UNRESTRICTED COMMERCIAL DISTRIBUTION\r?$').Groups[1].Value
Assert-True ($heading -ceq 'UNSIGNED INTERNAL TESTING CANDIDATE') 'RELEASE_STATUS.md calls an unsigned build an unsigned internal testing candidate'
$gate = [regex]::Match($pc1Text, '\$status -match ''([^'']+)''').Groups[1].Value
Assert-True ($gate -ne '' -and $heading -match $gate) 'the PC 1 deployment gate recognises the heading the builder writes'
Assert-True ('# UNSIGNED RELEASE CANDIDATE - NOT APPROVED FOR UNRESTRICTED COMMERCIAL DISTRIBUTION' -match $gate) 'the gate still recognises packages that were built before the heading changed'
Assert-True ('# SIGNATURES VERIFIED - PHYSICAL ACCEPTANCE STILL REQUIRED' -notmatch $gate) 'the gate does not fire for a signed package'

$labelPattern = [regex]::Match($buildText, '\$ReleaseLabel -cnotmatch ''([^'']+)''').Groups[1].Value
Assert-True ($labelPattern -ne '') 'the builder validates -ReleaseLabel'
foreach ($good in '1.0.1-rc1', 'rc1', 'A_b-c.9', ('a' * 41)) { Assert-True ($good -cmatch $labelPattern) "label '$good' is accepted" }
foreach ($bad in '..\evil', '../evil', 'a b', '-x', '.x', 'a/b', 'a:b', ('a' * 42), "x`n", "x`r`n", 'x*') {
    Assert-True ($bad -cnotmatch $labelPattern) ("label '" + ($bad -replace "`r", '\r' -replace "`n", '\n') + "' is rejected")
}

$write = $buildText.IndexOf('WriteAllText((Join-Path $releaseRoot "RELEASE-MANIFEST.json")')
$contentCheck = $buildText.IndexOf('Assert-ReleaseContent -Root $releaseRoot')
$checksums = $buildText.IndexOf('$manifest = Join-Path $releaseRoot "SHA256SUMS.txt"')
Assert-True ($write -gt 0 -and $contentCheck -gt $write -and $checksums -gt $contentCheck) 'the manifest is written before the content check and the checksum file, so both cover it'
Assert-True ($buildText.Contains('-SignatureResults $signatureResults') -and $buildText.Contains('-MigrationOrder $migrationOrder') -and $buildText.Contains('-ReleaseLabel $ReleaseLabel')) 'the builder passes the signature results, the migration order and the label to the manifest'

foreach ($name in 'Build-ProductionRelease.ps1', 'ReleasePreflight.ps1', 'Complete-Pc1Deployment.ps1') {
    $bytes = [IO.File]::ReadAllBytes((Join-Path $deploy $name))
    Assert-True (@($bytes | Where-Object { $_ -gt 127 }).Count -eq 0) "$name is ASCII only (Windows PowerShell 5.1 reads a script without a byte-order mark as ANSI)"
}
# --- 7. One PC's LAN certificate approval never ships ------------------------------------------------------------------------
# It was published into every package, and the server then refused to start with the HTTPS settings Install-Server.ps1 writes.
$lanRoot = Join-Path ([IO.Path]::GetTempPath()) ('gcms-lantls-' + [guid]::NewGuid().ToString('N'))
try {
    [void](New-Item -ItemType Directory -Path (Join-Path $lanRoot 'Server') -Force)
    [IO.File]::WriteAllText((Join-Path $lanRoot 'Server\appsettings.json'), '{ "AllowedHosts": "*" }')
    $clean = $null
    try { Assert-ReleaseContent -Root $lanRoot } catch { $clean = $_.Exception.Message }
    Assert-True ($null -eq $clean) 'control: the ordinary server settings file is accepted'
    [IO.File]::WriteAllText((Join-Path $lanRoot 'Server\appsettings.LanTls.json'), '{ "LanTls": { "Enabled": true } }')
    $refused = $null
    try { Assert-ReleaseContent -Root $lanRoot } catch { $refused = $_.Exception.Message }
    Assert-True ($refused -and $refused -match 'appsettings\.LanTls\.json') 'a package carrying a LAN certificate approval is rejected'
}
finally { Remove-Item -LiteralPath $lanRoot -Recurse -Force -ErrorAction SilentlyContinue }

Write-Host 'ReleaseManifest tests complete.'
