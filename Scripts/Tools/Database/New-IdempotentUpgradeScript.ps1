<#
.SYNOPSIS
    Generates the reviewable, idempotent, all-or-nothing schema upgrade script from the EF Core migrations.

.DESCRIPTION
    Runs `dotnet ef migrations script --idempotent` offline (no database connection is made) and rewrites only the
    transaction handling:

      * EF wraps every migration in its own START TRANSACTION ... COMMIT. Those pairs are removed.
      * The whole script is wrapped in ONE  BEGIN; ... COMMIT;  after  SET LOCAL lock_timeout.

    The result has three properties that a production upgrade needs:

      1. Atomic     - if any statement in any migration fails, nothing is applied and the database is exactly as it was.
      2. Idempotent - every migration block is guarded by "__EFMigrationsHistory", so migrations that are already
                      applied are skipped and a second run changes nothing.
      3. Reviewable - it is plain SQL in one file; the SHA-256 is written next to it.

    Everything else is byte-for-byte what EF generated (the UTF-8 byte-order mark is dropped because psql does not accept
    it; carriage returns inside function bodies are kept). EF indents the lines of each migration by four spaces inside
    its guard block, so stored PL/pgSQL function text can differ from a database that was migrated directly by
    whitespace only; behaviour is identical.

    The script is deterministic: the same migrations always produce the same bytes and the same hash.

    It never connects to a database and never reads a password. Apply it with psql, as the database owner, after a
    fresh verified backup and with the application stopped:

        psql -v ON_ERROR_STOP=1 -d <database> -f <OutputPath>

.PARAMETER OutputPath
    Where to write the script. Keep it outside the repository and outside the Release folder.

.PARAMETER Configuration
    Build configuration EF uses to load the migrations (default Release).

.PARAMETER NoBuild
    Reuse the existing build output instead of building first.

.PARAMETER LockTimeoutSeconds
    Written into the script as SET LOCAL lock_timeout, so a stray connection holding a lock makes the upgrade fail fast
    (and roll back) instead of waiting indefinitely. Default 15.

.PARAMETER Force
    Overwrite OutputPath if it exists.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$OutputPath,
    [ValidateSet("Debug", "Release")]
    [string]$Configuration = "Release",
    [switch]$NoBuild,
    [ValidateRange(1, 600)]
    [int]$LockTimeoutSeconds = 15,
    [switch]$Force
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..\..\..")).Path
$apiProject = Join-Path $repoRoot "Backend\GamingCafe.Api.csproj"
if (-not (Test-Path -LiteralPath $apiProject)) { throw "API project not found: $apiProject" }

$outputFull = [IO.Path]::GetFullPath($OutputPath)
if ((Test-Path -LiteralPath $outputFull) -and -not $Force) { throw "Output already exists: $outputFull (use -Force to overwrite)." }
$outputDir = Split-Path -Parent $outputFull
if (-not (Test-Path -LiteralPath $outputDir)) { New-Item -ItemType Directory -Path $outputDir | Out-Null }

# EF design-time needs a syntactically valid provider connection, but generating a script never connects to it.
$priorConnection = $env:GAMINGCAFE_MIGRATIONS_CONNECTION
$rawFile = Join-Path ([IO.Path]::GetTempPath()) ("gcms-idempotent-" + [Guid]::NewGuid().ToString("N") + ".sql")
try {
    $env:GAMINGCAFE_MIGRATIONS_CONNECTION = "Host=build-metadata.invalid;Database=gamingcafe_schema;Username=build"
    $efArguments = @("ef", "migrations", "script", "--idempotent", "--project", $apiProject, "--configuration", $Configuration, "--output", $rawFile)
    if ($NoBuild) { $efArguments += "--no-build" }
    Push-Location $repoRoot
    try { & dotnet @efArguments | Out-Host } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $rawFile -PathType Leaf)) { throw "EF could not generate the idempotent script." }

    $bytes = [IO.File]::ReadAllBytes($rawFile)
    $start = 0
    if ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF) { $start = 3 }
    $utf8 = New-Object System.Text.UTF8Encoding($false, $true)
    $text = $utf8.GetString($bytes, $start, $bytes.Length - $start)
}
finally {
    if ($null -eq $priorConnection) { Remove-Item Env:GAMINGCAFE_MIGRATIONS_CONNECTION -ErrorAction SilentlyContinue }
    else { $env:GAMINGCAFE_MIGRATIONS_CONNECTION = $priorConnection }
    Remove-Item -LiteralPath $rawFile -Force -ErrorAction SilentlyContinue
}

# --- Validate the shape EF produced before touching it -------------------------------------------------------------
$begins = [regex]::Matches($text, '(?m)^START TRANSACTION;\r?$').Count
$commits = [regex]::Matches($text, '(?m)^COMMIT;\r?$').Count
$guards = [regex]::Matches($text, '(?m)^    IF NOT EXISTS\(SELECT 1 FROM "__EFMigrationsHistory" WHERE "MigrationId" = ''([^'']+)''\) THEN\r?$')
$migrationIds = @($guards | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
if ($begins -lt 1 -or $begins -ne $commits) { throw "Unexpected transaction structure from EF: $begins START TRANSACTION vs $commits COMMIT." }
if ($migrationIds.Count -ne $begins) { throw "Expected one transaction per migration, found $begins transactions for $($migrationIds.Count) migrations." }
if ($text -match '(?im)^\s*(BEGIN|ROLLBACK|SAVEPOINT)\s*;') { throw "The generated script already contains explicit transaction control that this tool does not rewrite." }

# --- Rewrite the transaction handling only -------------------------------------------------------------------------
$eol = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
$body = [regex]::Replace($text, '(?m)^(?:START TRANSACTION|COMMIT);\r?\n', '')
if ($body -match '(?m)^(START TRANSACTION|COMMIT);') { throw "Transaction statements remain after rewriting." }

$header = @(
    "-- GCMS idempotent schema upgrade: EF Core migrations $($migrationIds[0]) .. $($migrationIds[-1]) ($($migrationIds.Count) migrations).",
    "-- Generated by Scripts/Tools/Database/New-IdempotentUpgradeScript.ps1 from 'dotnet ef migrations script --idempotent'.",
    "--",
    "-- ATOMIC     One transaction for the whole script. If any statement fails, nothing is applied.",
    "-- IDEMPOTENT Each migration is guarded by __EFMigrationsHistory; applied migrations are skipped, a second run changes nothing.",
    "-- SAFE       lock_timeout is set so a blocked ALTER fails (and rolls back) after $LockTimeoutSeconds s instead of waiting.",
    "--",
    "-- Run as the database owner, with the application stopped, right after a fresh verified backup:",
    "--     psql -v ON_ERROR_STOP=1 -d <database> -f <this file>",
    "-- Only EF's per-migration START TRANSACTION/COMMIT pairs were replaced by the single BEGIN/COMMIT below.",
    ""
) -join $eol

$final = $header + $eol + "BEGIN;" + $eol + "SET LOCAL lock_timeout = '${LockTimeoutSeconds}s';" + $eol + $eol + $body.TrimEnd() + $eol + $eol + "COMMIT;" + $eol
[IO.File]::WriteAllBytes($outputFull, $utf8.GetBytes($final))

$hash = (Get-FileHash -LiteralPath $outputFull -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath ($outputFull + ".sha256") -Value ("{0} *{1}" -f $hash, (Split-Path -Leaf $outputFull)) -Encoding ascii

Write-Host "Wrote $outputFull"
Write-Host "  migrations: $($migrationIds.Count) ($($migrationIds[0]) .. $($migrationIds[-1]))"
Write-Host "  transactions: 1 (replaced $begins per-migration pairs)"
Write-Host "  sha256: $hash"
