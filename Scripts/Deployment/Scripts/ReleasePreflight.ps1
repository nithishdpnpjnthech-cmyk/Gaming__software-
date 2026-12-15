function Assert-ClientPayloadMatchesPublishedFiles {
    param([Parameter(Mandatory = $true)][string]$ZipPath, [Parameter(Mandatory = $true)][string]$ClientRoot)

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $expected = @{}
    foreach ($directory in @('Agent', 'LockScreen', 'Scripts', 'Configuration')) {
        $base = Join-Path $ClientRoot $directory
        if (-not (Test-Path -LiteralPath $base -PathType Container)) { throw "Missing published Client directory: $directory" }
        foreach ($file in Get-ChildItem -LiteralPath $base -Recurse -File -Force) {
            if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Client payload contains a reparse point: $($file.FullName)" }
            $name = $file.FullName.Substring($ClientRoot.TrimEnd('\', '/').Length + 1).Replace('\', '/')
            $expected[$name] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        }
    }
    foreach ($required in @('Agent/GamingCafe.ClientAgent.exe', 'LockScreen/GamingCafe.LockScreen.exe',
        'LockScreen/GamingCafe.LockScreen.dll', 'Scripts/Install-ClientSuite.ps1',
        'Scripts/Apply-LockScreenHardening.ps1', 'Configuration/agent_config.template.json')) {
        if (-not $expected.ContainsKey($required)) { throw "Missing required Client payload component: $required" }
    }
    $seen = @{}
    $archive = [IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.Replace('\', '/')
            if ($name.EndsWith('/')) { continue }
            if ($name.StartsWith('/') -or $name -match '(^|/)(\.\.?|)(/|$)' -or
                $seen.ContainsKey($name) -or -not $expected.ContainsKey($name)) {
                throw "Unexpected or duplicate Client payload entry: $name"
            }
            $stream = $entry.Open()
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '') }
            finally { $sha.Dispose(); $stream.Dispose() }
            if ($hash -cne $expected[$name]) { throw "Client payload hash mismatch: $name" }
            $seen[$name] = $true
        }
    } finally { $archive.Dispose() }
    if ($seen.Count -ne $expected.Count) { throw 'Client payload is missing one or more published files.' }
    Write-Host "[OK] Client payload matches $($seen.Count) published files."
}

function Get-ReleaseSource {
    param([string]$Repository, [string]$OutputDirectory)

    $baseCommit = & git -C $Repository rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw "Git could not resolve the release source base commit." }
    $conflicts = & git -C $Repository ls-files --unmerged
    if ($LASTEXITCODE -ne 0 -or $conflicts) { throw "Resolve Git index conflicts before building a release." }
    $status = & git --no-optional-locks -C $Repository status --porcelain=v1 --untracked-files=all
    if ($LASTEXITCODE -ne 0) { throw "Git could not determine the release working-tree status." }

    # NUL-delimited paths avoid Git quoting and preserve Unicode filenames.
    $start = New-Object System.Diagnostics.ProcessStartInfo
    $start.FileName = "git"
    $start.WorkingDirectory = $Repository
    $start.Arguments = "ls-files --cached --others --exclude-standard -z"
    $start.UseShellExecute = $false
    $start.RedirectStandardOutput = $true
    $start.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $process = [System.Diagnostics.Process]::Start($start)
    try {
        $paths = $process.StandardOutput.ReadToEnd().Split([char[]]@([char]0), [StringSplitOptions]::RemoveEmptyEntries)
        $process.WaitForExit()
        if ($process.ExitCode -ne 0) { throw "Git could not enumerate release source files." }
    }
    finally { $process.Dispose() }

    [Array]::Sort($paths, [StringComparer]::Ordinal)
    $outputPrefix = $OutputDirectory.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    $listing = New-Object System.Text.StringBuilder
    foreach ($path in $paths) {
        $fullPath = [IO.Path]::GetFullPath((Join-Path $Repository $path))
        if ($fullPath.StartsWith($outputPrefix, [StringComparison]::OrdinalIgnoreCase)) { continue }
        if (Test-Path -LiteralPath $fullPath -PathType Container) {
            throw "Cannot fingerprint source directory '$path' from the Git index. Check for unsupported Git submodules."
        }
        $hash = if (Test-Path -LiteralPath $fullPath -PathType Leaf) {
            (Get-FileHash -LiteralPath $fullPath -Algorithm SHA256).Hash
        } else { "MISSING" }
        [void]$listing.Append($path).Append([char]0).Append($hash).Append([char]0)
    }
    $sha = [Security.Cryptography.SHA256]::Create()
    try {
        $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($listing.ToString()))).Replace("-", "")
    }
    finally { $sha.Dispose() }

    [ordered]@{
        baseCommit = [string]$baseCommit
        hasUncommittedChanges = [bool]$status
        workingTreeSha256 = $digest
        fingerprintScope = "Ordinal-sorted Git-tracked and unignored untracked paths and their working-tree file hashes, excluding this output directory. Deleted files are marked MISSING."
    }
}

function Assert-ReleaseContent {
    param([string]$Root)

    $issues = foreach ($file in Get-ChildItem -LiteralPath $Root -Recurse -Force -File) {
        $relativePath = $file.FullName.Substring($Root.Length + 1)
        if ($relativePath -match '(?i)(?:^|[\\/])Backup(?:[\\/]|$)' -or
            $relativePath -match '(?i)(?:^|[\\/])Logs[\\/].+' -or
            ($file.Extension -eq '.sql' -and $file.Name -match '(?i)(?:backup|dump|pre_phase)')) {
            "$relativePath (prohibited backup, dump, or operational log artifact)"
            continue
        }
        if ($file.Name -match '^(?:02_seeds\.sql|03_session_schema\.sql|identity\.bin|credential\.bin|administrative_lock\.bin|session_ordering\.bin|throttle\.json|maintenance_outbox\.json|secrets\.json|appsettings\.(?:development|local|lantls|[^.]+\.local)\.json)$|^\.env(?:\.|$)|\.(?:key|pfx|p12|snk|ppk|jks|keystore|bak|dump|dmp|bkf)$' -or
            $file.Name -match '(?i)\.sql\.(?:gz|zip)$') {
            "$relativePath (forbidden configuration, seed, backup, credential, or key file)"
            continue
        }
        if ($file.Extension -notmatch '^\.(?:json|jsonc|xml|config|ini|toml|ya?ml|env|properties|conf|cfg|ps1|psm1|psd1|bat|cmd|sh|sql|js|mjs|cjs|html?|css|map|md|txt|csv|pem|crt|cer)$') { continue }

        $content = Get-Content -LiteralPath $file.FullName -Raw
        if (!$content) { continue }
        if ($content -match '-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----|PuTTY-User-Key-File-[0-9]+:') {
            "$relativePath (private key material)"
        }
        if ($content -cmatch '\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{16,}\b|\b(?:gh[pousr]_[A-Za-z0-9]{30,}|github_pat_[A-Za-z0-9_]{40,}|AKIA[A-Z0-9]{16})\b') {
            "$relativePath (token or access-key pattern)"
        }
        if ($content -match '(?:(?:postgres(?:ql)?|mysql|sqlserver|mongodb(?:\+srv)?|redis(?:s)?)://[^\s''"<>]+|https?://[^\s/:''"<>]+:[^\s/@''"<>]+@)' -and
            $file.Extension -notin @('.md', '.txt')) {
            "$relativePath (literal database connection URI or URL credentials)"
        }

        if ($file.Extension -in @('.md', '.txt', '.map', '.css')) { continue }
        if ($content -match '\b(?:Password|Pwd)\s*=\s*(?:design|postgres)\b') {
            "$relativePath (known development database password)"
        }
        $template = $file.Name -match '\.template\.(?:json|ya?ml|ini|config)$'
        $config = $file.Extension -match '^\.(?:jsonc?|xml|config|ini|toml|ya?ml|env|properties|conf|cfg)$' -and
            $file.Name -notmatch '\.(?:deps|runtimeconfig)\.json$'
        if ($config -and $content -match '(?i)(?<![\w.-])(?:localhost|127\.0\.0\.1|::1)(?=$|[^\w.-])|(?i)["'']?UseInMemoryDatabase["'']?\s*[:=]\s*["'']?true\b') {
            "$relativePath (loopback endpoint or in-memory database in configuration)"
        }
        $connectionPattern = '(?i)\b(?:Host|Server|Data Source|Address)\s*=\s*[^;\r\n''"<>]+\s*;\s*(?:[A-Za-z][A-Za-z ]*\s*=\s*[^;\r\n''"<>]+\s*;\s*)*(?:Database|Initial Catalog|User(?:name| ID)|Password|Pwd)\s*=\s*[^;\r\n''"<>]+'
        foreach ($match in [regex]::Matches($content, $connectionPattern)) {
            if ($template -and $match.Value -match '^(?:[A-Za-z][A-Za-z ]*\s*=\s*\{\{[A-Z][A-Z0-9_]*\}\}\s*;\s*)*[A-Za-z][A-Za-z ]*\s*=\s*\{\{[A-Z][A-Z0-9_]*\}\}\s*$') { continue }
            "$relativePath (literal database connection string)"
        }
        $secretKey = '(?:[\w.-]+[:_])?(?:(?:db|postgres|admin|smtp|service)?password|pwd|jwt[_-]?secret(?:[_-]?key)?|secret[_-]?key|api[_-]?key|client[_-]?secret|private[_-]?key|access[_-]?token|bearer[_-]?token|signing[_-]?key|connection[_-]?string|default[_-]?connection)'
        $secretPattern = '(?im)(?<![\w-])' + $secretKey + '["'']?\s*[:=]\s*(?<quote>["''])(?<value>[^\r\n"'']+)\k<quote>'
        if ($config) {
            $secretPattern += '|(?im)^[ \t]*' + $secretKey + '[ \t]*[:=][ \t]*(?<plain>[^\s"''#{][^\r\n]*)'
        }
        foreach ($match in [regex]::Matches($content, $secretPattern)) {
            $value = ($match.Groups['value'].Value + $match.Groups['plain'].Value).Trim()
            if (!$value -or $value -in @('null', '~')) { continue }
            if ($template -and ($value -match '^\{\{[A-Z][A-Z0-9_]*\}\}$' -or
                $value -match '^(?:[A-Za-z][A-Za-z ]*=\{\{[A-Z][A-Z0-9_]*\}\};)*[A-Za-z][A-Za-z ]*=\{\{[A-Z][A-Z0-9_]*\}\}$')) { continue }
            "$relativePath (literal secret or connection setting)"
        }
        if ($file.Extension -eq '.sql' -and $content -match '(?i)\bPASSWORD\s+''[^'']+''') {
            "$relativePath (literal SQL password)"
        }
    }

    if ($issues) {
        throw "Release content check failed. Remove unsafe output or use placeholder-only templates:`n$(@($issues | Sort-Object -Unique) -join "`n")"
    }
}

function Get-ReleaseChecksums {
    param([string]$Root)

    Get-ChildItem -LiteralPath $Root -Recurse -Force -File |
        Where-Object { $_.FullName -ne (Join-Path $Root "SHA256SUMS.txt") -and
            -not $_.FullName.StartsWith((Join-Path $Root "Checksums") + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) } |
        Sort-Object FullName |
        ForEach-Object {
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            $relativePath = $_.FullName.Substring($Root.Length + 1).Replace('\', '/')
            "$hash *$relativePath"
        }
}

# The migrations a release's offline EF SQL must contain, in the order EF applies them (ordinal by id). The optional membership
# migration is compiled out of the default build (Backend/GamingCafe.Api.csproj) and is deliberately absent. This list went stale once
# (18 entries against 24 real migrations) and stopped every release build, so Scripts/Tests/ReleaseMigrationList.Tests.ps1 compares it
# with the migration sources: add a new migration here in the same change that adds it.
function Get-RequiredReleaseMigrationIds {
    @(
        '20261202120000_InitialPostgreSqlSchema'
        '20261203120000_BranchFoundation'
        '20261203120000_PricingSnapshotAndQuotes'
        '20261203121000_StationFoundation'
        '20261203122000_EnrollmentRevision'
        '20261203170000_K01LayoutsAndTelemetry'
        '20261203202951_BusinessModulesAndArenaActions'
        '20261204190000_CommandLifecycle'
        '20261204200000_CommandObservation'
        '20261206160000_SessionRevision'
        '20261206170000_DeviceSessionRevision'
        '20261206180000_SessionTransferEvent'
        '20261207120000_SessionOperationIdempotency'
        '20261207130000_DurableSessionCompletionLock'
        '20261207140000_SessionInvoiceFinalization'
        '20261208100000_AuthRefreshAndBranchScope'
        '20261208100000_SessionEventTypesUnion'
        '20261208101000_BranchScopeBusinessModules'
        '20261208120000_SessionFinalInvoices'
        '20261209100000_ApprovedGameLaunchCatalog'
        '20261209110000_GameCatalogArtwork'
        '20261209140000_UserNotificationsAndCustomerWallets'
        '20261209180000_HumanSecurityRevision'
        '20261210120000_ReferentialIntegrityFollowUp'
        '20261213120000_BookingOccupancyProtection'
        '20261213140010_CustomerPortalAndDeviceEnrollment'
        '20261213181133_SessionActivationRecovery'
        '20261213190238_CustomerSelfServiceExtensions'
        '20261214051748_FoodOrderingAndPhotos'
        '20261215090000_RemoteCommandTypes'
    )
}

function Test-ReleaseMigrationSql {
    param([string]$SqlPath)

    $sql = Get-Content -LiteralPath $SqlPath -Raw
    $required = @(Get-RequiredReleaseMigrationIds)
    $pattern = '(?is)INSERT\s+INTO\s+"__EFMigrationsHistory"\s*\(\s*"MigrationId"\s*,\s*"ProductVersion"\s*\)\s*VALUES\s*\(\s*''([^'']+)''\s*,\s*''[^'']+''\s*\)\s*;'
    $entries = @([regex]::Matches($sql, $pattern))
    if ($entries.Count -ne $required.Count) {
        throw "Offline EF SQL must contain exactly $($required.Count) migration history entries. Found $($entries.Count)."
    }
    $last = $entries[-1]
    if ($sql.Substring($last.Index + $last.Length) -cnotmatch '^\s*COMMIT;\s*$') {
        throw "Offline EF SQL is missing the final migration commit or contains unexpected trailing content."
    }
    $checks = @(
        @('CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+notification_outbox', 'ADD\s+COLUMN\s+IF\s+NOT\s+EXISTS\s+desired_kiosk_state'),
        @('CREATE\s+TABLE\s+branches'),
        @('CREATE\s+TABLE\s+IF\s+NOT\s+EXISTS\s+pricing_quotes'),
        @('CREATE\s+TABLE\s+stations', 'ADD\s+COLUMN\s+station_id', 'CREATE\s+TRIGGER\s+trg_devices_sync_station'),
        @('ADD\s+COLUMN\s+enrollment_revision')
    )
    $start = 0
    for ($i = 0; $i -lt $required.Count; $i++) {
        if ($entries[$i].Groups[1].Value -cne $required[$i]) {
            throw "Offline EF SQL migration order differs at position $($i + 1). Expected '$($required[$i])'."
        }
        $body = $sql.Substring($start, $entries[$i].Index - $start)
        if ($i -lt $checks.Count) {
            foreach ($check in $checks[$i]) {
                if ($body -notmatch $check) { throw "Offline EF SQL for '$($required[$i])' is missing required DDL matching '$check'." }
            }
        }
        $start = $entries[$i].Index + $entries[$i].Length
    }
    $entries | ForEach-Object { $_.Groups[1].Value }
}

function Assert-ReleaseMigrationResources {
    param([string]$Dotnet, [string]$ServerDirectory, [string]$ScratchDirectory)

    $probeDirectory = Join-Path $ScratchDirectory "ResourceProbe"
    New-Item -ItemType Directory -Path $probeDirectory -Force | Out-Null
    $project = Join-Path $probeDirectory "ResourceProbe.csproj"
    @'
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <UseAppHost>false</UseAppHost>
    <NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
</Project>
'@ | Set-Content -LiteralPath $project -Encoding UTF8
    $probe = Join-Path $probeDirectory "Program.cs"
    @'
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

using var stream = File.OpenRead(args[0]);
using var pe = new PEReader(stream);
var metadata = pe.GetMetadataReader();
var resources = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress);
foreach (var handle in metadata.ManifestResources)
{
    var resource = metadata.GetManifestResource(handle);
    var name = metadata.GetString(resource.Name);
    if (!resource.Implementation.IsNil || !name.StartsWith("GamingCafe.Api.Database.Migrations.", StringComparison.Ordinal))
        continue;
    var offset = checked((int)resource.Offset);
    var reader = resources.GetReader(offset, resources.Length - offset);
    var bytes = reader.ReadBytes(reader.ReadInt32());
    Console.WriteLine($"{name} {Convert.ToHexString(SHA256.HashData(bytes))}");
}
'@ | Set-Content -LiteralPath $probe -Encoding UTF8
    $probeOutput = Join-Path $probeDirectory "bin/probe"
    & $Dotnet build $project --source $probeDirectory --output $probeOutput --nologo --verbosity quiet | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Could not build the local API resource inspector. Check the .NET 10 SDK." }
    $assembly = Join-Path $ServerDirectory "GamingCafe.Api.dll"
    $output = & $Dotnet (Join-Path $probeOutput "ResourceProbe.dll") $assembly
    if ($LASTEXITCODE -ne 0) { throw "Could not inspect embedded migrations in '$assembly'. Check the .NET 10 SDK and published API." }
    $hashes = @{}
    foreach ($line in $output) {
        if ($line -match '^(GamingCafe\.Api\.Database\.Migrations\.\S+) ([A-F0-9]{64})$') {
            $hashes.Add($Matches[1], $Matches[2])
        }
    }
    foreach ($script in @("06_branch_foundation.sql", "07_stations.sql", "08_notification_outbox_and_maintenance.sql", "09_enrollment_revision.sql", "09_pricing_snapshot_and_quotes.sql", "11_command_lifecycle.sql", "12_command_observation.sql", "13_session_revision.sql", "14_device_session_revision.sql", "15_session_transfer_event.sql")) {
        $packaged = Join-Path $ServerDirectory "Database/Scripts/$script"
        $name = "GamingCafe.Api.Database.Migrations.$script"
        if (!(Test-Path -LiteralPath $packaged -PathType Leaf) -or !$hashes.ContainsKey($name)) {
            throw "Release migration '$script' is missing from the packaged SQL or embedded API resources."
        }
        if ($hashes[$name] -ne (Get-FileHash -LiteralPath $packaged -Algorithm SHA256).Hash) {
            throw "Embedded migration '$script' differs from the packaged SQL file. Rebuild from one source snapshot."
        }
    }
}

function Test-ReleaseAuthenticodeSignature {
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [switch]$RequireSigned
    )

    $targets = Get-ChildItem -LiteralPath $Root -Recurse -File | Where-Object {
        $_.Extension -in @('.exe', '.ps1')
    }
    $results = foreach ($file in $targets) {
        $sig = Get-AuthenticodeSignature -LiteralPath $file.FullName
        [pscustomobject]@{
            RelativePath = $file.FullName.Substring($Root.Length + 1)
            Status = [string]$sig.Status
            Signer = if ($sig.SignerCertificate) { $sig.SignerCertificate.Subject } else { $null }
            Thumbprint = if ($sig.SignerCertificate) { $sig.SignerCertificate.Thumbprint } else { $null }
            ValidFromUtc = if ($sig.SignerCertificate) { $sig.SignerCertificate.NotBefore.ToUniversalTime().ToString('o') } else { $null }
            ValidUntilUtc = if ($sig.SignerCertificate) { $sig.SignerCertificate.NotAfter.ToUniversalTime().ToString('o') } else { $null }
            Timestamp = if ($sig.TimeStamperCertificate) { $sig.TimeStamperCertificate.Subject } else { $null }
        }
    }
    $invalid = @($results | Where-Object { $_.Status -ne 'Valid' })
    if ($RequireSigned -and $invalid.Count -gt 0) {
        $summary = ($invalid | Select-Object -First 10 | ForEach-Object { "$($_.RelativePath): $($_.Status)" }) -join "`n"
        throw "Authenticode signature verification failed for $($invalid.Count) release artifact(s):`n$summary"
    }
    return $results
}

function New-ReleaseManifest {
    <#
    .SYNOPSIS
        One machine-readable record of what a release candidate is made from: the source commit and working-tree
        fingerprint, the tool versions, every key component with its version, SHA-256 and Authenticode status, the Admin
        dashboard build, the database scripts and the migration order. It also states what the package is NOT: an unsigned
        build is an internal testing candidate, and physical acceptance is always pending.
        The manifest holds no absolute paths, host names or credentials.
    #>
    param(
        [Parameter(Mandatory = $true)][string]$Root,
        [Parameter(Mandatory = $true)][System.Collections.IDictionary]$Source,
        [Parameter(Mandatory = $true)][AllowEmptyCollection()][object[]]$SignatureResults,
        [string[]]$MigrationOrder = @(),
        [string]$ReleaseLabel,
        [System.Collections.IDictionary]$Tools = @{},
        [ValidateSet('None', 'Internal', 'Commercial')][string]$SigningMode = 'None'
    )

    # Test-ReleaseAuthenticodeSignature reports paths relative to the root with the platform separator.
    $signatures = @{}
    foreach ($signature in $SignatureResults) {
        $signatures[([string]$signature.RelativePath).Replace('\', '/').ToLowerInvariant()] = $signature
    }
    $unsigned = @($SignatureResults | Where-Object { $_.Status -ne 'Valid' })

    function Get-SignatureSummary([string]$RelativePath, [string]$FullPath) {
        $entry = $signatures[$RelativePath.ToLowerInvariant()]
        if ($null -ne $entry) {
            return [ordered]@{ status = [string]$entry.Status; signer = $entry.Signer;
                thumbprint = $(if ($entry.PSObject.Properties['Thumbprint']) { $entry.Thumbprint } else { $null });
                validFromUtc = $(if ($entry.PSObject.Properties['ValidFromUtc']) { $entry.ValidFromUtc } else { $null });
                validUntilUtc = $(if ($entry.PSObject.Properties['ValidUntilUtc']) { $entry.ValidUntilUtc } else { $null });
                timestampAuthority = $(if ($entry.PSObject.Properties['Timestamp']) { $entry.Timestamp } else { $null }) }
        }
        # The release-wide inspection covers .exe and .ps1 files; any other listed component (the .dll files) is inspected here.
        $direct = Get-AuthenticodeSignature -LiteralPath $FullPath
        return [ordered]@{
            status = [string]$direct.Status
            signer = $(if ($direct.SignerCertificate) { $direct.SignerCertificate.Subject } else { $null })
            thumbprint = $(if ($direct.SignerCertificate) { $direct.SignerCertificate.Thumbprint } else { $null })
            validFromUtc = $(if ($direct.SignerCertificate) { $direct.SignerCertificate.NotBefore.ToUniversalTime().ToString('o') } else { $null })
            validUntilUtc = $(if ($direct.SignerCertificate) { $direct.SignerCertificate.NotAfter.ToUniversalTime().ToString('o') } else { $null })
            timestampAuthority = $(if ($direct.TimeStamperCertificate) { $direct.TimeStamperCertificate.Subject } else { $null })
        }
    }

    function Get-FileRecord([string]$RelativePath, [string]$Name, [string]$Role) {
        $full = Join-Path $Root ($RelativePath.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $full -PathType Leaf)) { throw "Release manifest: expected file is missing: $RelativePath" }
        $item = Get-Item -LiteralPath $full
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($full)
        return [ordered]@{
            name           = $Name
            role           = $Role
            path           = $RelativePath
            fileVersion    = $info.FileVersion
            productVersion = $info.ProductVersion
            sizeBytes      = $item.Length
            sha256         = (Get-FileHash -LiteralPath $full -Algorithm SHA256).Hash
            authenticode   = Get-SignatureSummary $RelativePath $full
        }
    }

    function Get-TreeDigest([string]$RelativeDirectory, [string]$Extension) {
        $directory = Join-Path $Root ($RelativeDirectory.Replace('/', '\'))
        if (-not (Test-Path -LiteralPath $directory -PathType Container)) { throw "Release manifest: expected folder is missing: $RelativeDirectory" }
        $entries = New-Object 'System.Collections.Generic.List[string]'
        foreach ($file in Get-ChildItem -LiteralPath $directory -Recurse -File) {
            if ($Extension -and $file.Extension -ine $Extension) { continue }
            $entries.Add($file.FullName.Substring($directory.Length + 1).Replace('\', '/') + [char]0 + (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash)
        }
        $entries.Sort([StringComparer]::Ordinal)
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $digest = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($entries -join [string][char]0)))).Replace('-', '') }
        finally { $sha.Dispose() }
        return [ordered]@{ fileCount = $entries.Count; aggregateSha256 = $digest }
    }

    function Get-ScriptRecords([string]$RelativeDirectory, [string]$Role) {
        $directory = Join-Path $Root ($RelativeDirectory.Replace('/', '\'))
        $records = @()
        foreach ($file in @(Get-ChildItem -LiteralPath $directory -File | Where-Object { $_.Extension -ieq '.ps1' } | Sort-Object Name)) {
            $records += , (Get-FileRecord ($RelativeDirectory + '/' + $file.Name) $file.Name $Role)
        }
        return , $records
    }

    $components = @(
        (Get-FileRecord 'Server/GamingCafe.Api.exe' 'Backend API host' 'Backend binaries, self-contained win-x64 (entry point)'),
        (Get-FileRecord 'Server/GamingCafe.Api.dll' 'Backend API assembly' 'Backend application code and embedded migrations'),
        (Get-FileRecord 'Server/GamingCafe.Migrations.exe' 'Migration bundle' 'Explicit operator-run schema migration'),
        (Get-FileRecord 'Server/CertificateManager/GCMS-Server-Certificate-Manager.exe' 'Server certificate manager' 'Administrator-authorized LAN certificate configuration'),
        (Get-FileRecord 'Client/Agent/GamingCafe.ClientAgent.exe' 'Client Agent' 'Windows service: client protocol, kiosk enforcement, IPC server, companion supervision'),
        (Get-FileRecord 'Client/LockScreen/GamingCafe.LockScreen.exe' 'Lock Screen companion' 'Kiosk overlay, game launcher and Recovery Center'),
        (Get-FileRecord 'Client/LockScreen/GamingCafe.LockScreen.dll' 'Lock Screen assembly' 'Lock Screen, kiosk components and Recovery Center code'),
        (Get-FileRecord 'Client/GamingCafe.ClientSetup.exe' 'GamingCafe.ClientSetup.exe' 'The single Client installation entry point: setup wizard with the complete client payload embedded')
    )
    $scripts = @()
    $scripts += Get-ScriptRecords 'Client/Scripts' 'Client installation, hardening or recovery script'
    $scripts += Get-ScriptRecords 'Server/Scripts' 'Server installation or operations script'
    $scripts += Get-ScriptRecords 'Server/CertificateManager/Scripts' 'Server certificate management script'

    $wwwroot = Get-TreeDigest 'Server/wwwroot' ''
    $indexPath = Join-Path $Root 'Server\wwwroot\index.html'
    $database = Get-TreeDigest 'Server/Database/Scripts' '.sql'
    $notValid = @($components | Where-Object { $_.authenticode.status -ne 'Valid' } | ForEach-Object { $_.path })

    return [ordered]@{
        schema                     = 1
        releaseLabel               = $ReleaseLabel
        classification             = $(if ($unsigned.Count -gt 0 -or ($SigningMode -ne 'None' -and $notValid.Count -gt 0)) { 'unsigned internal testing candidate' } elseif ($SigningMode -eq 'Internal') { 'internally signed testing candidate' } elseif ($SigningMode -eq 'Commercial') { 'signed release candidate; public trust not independently verified' } else { 'signed release candidate' })
        signingMode                = $SigningMode
        physicalAcceptance         = 'PENDING: see Documentation/TWO_PC_ACCEPTANCE_CHECKLIST.md'
        generatedUtc               = [DateTime]::UtcNow.ToString('o')
        source                     = [ordered]@{
            baseCommit            = $Source['baseCommit']
            hasUncommittedChanges = $Source['hasUncommittedChanges']
            workingTreeSha256     = $Source['workingTreeSha256']
            fingerprintScope      = $Source['fingerprintScope']
        }
        tools                      = $Tools
        components                 = $components
        adminDashboard             = [ordered]@{
            path            = 'Server/wwwroot'
            fileCount       = $wwwroot.fileCount
            indexHtmlSha256 = (Get-FileHash -LiteralPath $indexPath -Algorithm SHA256).Hash
            aggregateSha256 = $wwwroot.aggregateSha256
        }
        database                   = [ordered]@{
            scriptPath      = 'Server/Database/Scripts'
            scriptCount     = $database.fileCount
            aggregateSha256 = $database.aggregateSha256
            migrationOrder  = @($MigrationOrder)
        }
        deploymentScripts          = $scripts
        unsignedArtifactCount      = $unsigned.Count
        componentsNotValidlySigned = $notValid
        notes                      = @(
            'A checksum proves integrity, not who published the file.',
            'Unsigned artifacts are for controlled internal testing only. Sign every executable and PowerShell script, then rebuild with -RequireAuthenticode before any wider use.',
            'The working-tree fingerprint covers Git-tracked and unignored untracked files at build time. Files added or changed afterwards, such as the tracker entry for this release, are not part of it.',
            'The release content check rejects key material, credentials, database backups and device identity files; none are packaged.'
        )
    }
}
