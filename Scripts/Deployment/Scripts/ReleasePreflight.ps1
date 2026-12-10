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
        if ($file.Name -match '^(?:02_seeds\.sql|03_session_schema\.sql|identity\.bin|credential\.bin|administrative_lock\.bin|session_ordering\.bin|throttle\.json|maintenance_outbox\.json|secrets\.json|appsettings\.(?:development|local|[^.]+\.local)\.json)$|^\.env(?:\.|$)|\.(?:key|pfx|p12|snk|ppk|jks|keystore|bak|dump|dmp|bkf)$' -or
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
        Where-Object { $_.FullName -ne (Join-Path $Root "SHA256SUMS.txt") } |
        Sort-Object FullName |
        ForEach-Object {
            $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            $relativePath = $_.FullName.Substring($Root.Length + 1).Replace('\', '/')
            "$hash *$relativePath"
        }
}

function Test-ReleaseMigrationSql {
    param([string]$SqlPath)

    $sql = Get-Content -LiteralPath $SqlPath -Raw
    $required = @(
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
        '20261208100000_SessionEventTypesUnion'
        '20261208120000_SessionFinalInvoices'
        '20261209180000_HumanSecurityRevision'
    )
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
        }
    }
    $invalid = @($results | Where-Object { $_.Status -ne 'Valid' })
    if ($RequireSigned -and $invalid.Count -gt 0) {
        $summary = ($invalid | Select-Object -First 10 | ForEach-Object { "$($_.RelativePath): $($_.Status)" }) -join "`n"
        throw "Authenticode signature verification failed for $($invalid.Count) release artifact(s):`n$summary"
    }
    return $results
}
