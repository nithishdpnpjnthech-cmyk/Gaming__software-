function Get-ReleaseSource {
    param([string]$Repository, [string]$OutputDirectory)

    $baseCommit = & git -C $Repository rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw "Git could not resolve the release source base commit." }
    $conflicts = & git -C $Repository ls-files --unmerged
    if ($LASTEXITCODE -ne 0 -or $conflicts) { throw "Resolve Git index conflicts before building a release." }
    $status = & git -C $Repository status --porcelain=v1 --untracked-files=all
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
        $paths = $process.StandardOutput.ReadToEnd().Split([char]0, [StringSplitOptions]::RemoveEmptyEntries)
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
        if ($file.Name -match '^(?:02_seeds\.sql|03_session_schema\.sql|identity\.bin|secrets\.json|appsettings\.(?:development|local|[^.]+\.local)\.json)$|^\.env(?:\.|$)|\.(?:key|pfx|p12|snk|ppk|jks|keystore)$') {
            "$relativePath (forbidden configuration, seed, or key file)"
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
        if ($content -match '(?:postgres(?:ql)?|mysql|sqlserver|mongodb(?:\+srv)?|redis(?:s)?)://[^\s''"<>]+' -and
            $file.Extension -notin @('.md', '.txt')) {
            "$relativePath (literal database connection URI)"
        }

        if ($file.Extension -in @('.md', '.txt', '.map', '.css')) { continue }
        $template = $file.Name -match '\.template\.(?:json|ya?ml|ini|config)$'
        $config = $file.Extension -match '^\.(?:jsonc?|xml|config|ini|toml|ya?ml|env|properties|conf|cfg)$' -and
            $file.Name -notmatch '\.(?:deps|runtimeconfig)\.json$'
        if ($config -and $content -match '(?i)(?<![\w.-])(?:localhost|127\.0\.0\.1|\[::1\])(?=$|[^\w.-])|(?i)["'']?UseInMemoryDatabase["'']?\s*[:=]\s*["'']?true\b') {
            "$relativePath (loopback endpoint or in-memory database in configuration)"
        }
        $connectionPattern = '(?i)\b(?:Host|Server|Data Source|Address)\s*=\s*[^;\r\n''"<>]+\s*;\s*(?:[A-Za-z][A-Za-z ]*\s*=\s*[^;\r\n''"<>]+\s*;\s*)*(?:Database|Initial Catalog|User(?:name| ID)|Password|Pwd)\s*=\s*[^;\r\n''"<>]+'
        foreach ($match in [regex]::Matches($content, $connectionPattern)) {
            if ($template -and $match.Value -match '^(?:[A-Za-z][A-Za-z ]*\s*=\s*\{\{[A-Z][A-Z0-9_]*\}\}\s*;\s*)*[A-Za-z][A-Za-z ]*\s*=\s*\{\{[A-Z][A-Z0-9_]*\}\}\s*$') { continue }
            "$relativePath (literal database connection string)"
        }
        $secretPattern = '(?im)(?<![\w-])(?:[\w.-]+[:_])?(?:password|pwd|jwtsecret|secretkey|apikey|clientsecret|privatekey|accesstoken|connectionstring|defaultconnection)["'']?\s*[:=]\s*(?<quote>["''])(?<value>[^\r\n"'']+)\k<quote>'
        if ($config) {
            $secretPattern += '|(?im)^(?:[ \t]*)(?:[\w.-]+[:_])?(?:password|pwd|jwtsecret|secretkey|apikey|clientsecret|privatekey|accesstoken|connectionstring|defaultconnection)[ \t]*[:=][ \t]*(?<plain>[^\s"''#{][^\r\n]*)'
        }
        foreach ($match in [regex]::Matches($content, $secretPattern)) {
            $value = ($match.Groups['value'].Value + $match.Groups['plain'].Value).Trim()
            if (!$value -or $value -in @('null', '~')) { continue }
            if ($template -and ($value -match '^\{\{[A-Z][A-Z0-9_]*\}\}$' -or
                $value -match '^(?:[A-Za-z][A-Za-z ]*=\{\{[A-Z][A-Z0-9_]*\}\};)*[A-Za-z][A-Za-z ]*=\{\{[A-Z][A-Z0-9_]*\}\}$')) { continue }
            "$relativePath (literal secret or connection setting)"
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
