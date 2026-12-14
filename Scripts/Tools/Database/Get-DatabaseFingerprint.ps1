<#
.SYNOPSIS
    Read-only row-count and content fingerprint of every table, to prove an upgrade or restore kept the data.

.DESCRIPTION
    For each table in schema public (except __EFMigrationsHistory) it prints  table|rows|md5 , where md5 is a hash of
    every row over a fixed list of columns. Only counts and hashes are written; no row data is ever printed or saved.
    The session is read-only (default_transaction_read_only) and uses UTC, so running it cannot change anything.

    Typical use around a migration:

      1. Before:  .\Get-DatabaseFingerprint.ps1 -DatabaseName gamingcafe_gcms -SaveColumnMap pre.columns.txt -OutFile pre.txt
      2. Upgrade.
      3. After:   .\Get-DatabaseFingerprint.ps1 -DatabaseName gamingcafe_gcms -ColumnMapFile pre.columns.txt -OutFile post.txt
      4. Compare: .\Get-DatabaseFingerprint.ps1 -Compare pre.txt,post.txt

    Step 3 hashes only the columns that existed in step 1, so columns an upgrade adds do not change the result, while any
    change to an existing value, row, or table is reported. Tables created by the upgrade are listed as "added" and do not
    fail the comparison. -Compare exits 1 when a pre-existing table lost or changed rows.

    The password is never accepted as a parameter: use a pgpass file or set PGPASSWORD in the session.
#>
[CmdletBinding(DefaultParameterSetName = "Fingerprint")]
param(
    [Parameter(Mandatory = $true, ParameterSetName = "Fingerprint")]
    [string]$DatabaseName,
    [Parameter(ParameterSetName = "Fingerprint")]
    [string]$ColumnMapFile,
    [Parameter(ParameterSetName = "Fingerprint")]
    [string]$SaveColumnMap,
    [Parameter(ParameterSetName = "Fingerprint")]
    [string]$OutFile,
    [Parameter(ParameterSetName = "Fingerprint")]
    [string]$PgUser = "postgres",
    [Parameter(ParameterSetName = "Fingerprint")]
    [string]$DbHost = "localhost",
    [Parameter(ParameterSetName = "Fingerprint")]
    [int]$DbPort = 5432,
    [Parameter(ParameterSetName = "Fingerprint")]
    [string]$PgBinDir = "",
    [Parameter(Mandatory = $true, ParameterSetName = "Compare")]
    [ValidateCount(2, 2)]
    [string[]]$Compare
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if ($PSCmdlet.ParameterSetName -eq "Compare") {
    function Read-Fingerprint([string]$path) {
        $map = [ordered]@{}
        foreach ($line in Get-Content -LiteralPath $path) {
            if (-not $line.Trim()) { continue }
            $parts = $line.Split('|')
            if ($parts.Count -ne 3) { throw "Not a fingerprint line in ${path}: $line" }
            $map[$parts[0]] = @{ Rows = [long]$parts[1]; Hash = $parts[2] }
        }
        return $map
    }
    $before = Read-Fingerprint $Compare[0]
    $after = Read-Fingerprint $Compare[1]
    $problems = 0
    foreach ($table in $before.Keys) {
        if (-not $after.Contains($table)) { Write-Host "MISSING  $table (existed before, gone after)" -ForegroundColor Red; $problems++; continue }
        $b = $before[$table]; $a = $after[$table]
        if ($b.Rows -ne $a.Rows) { Write-Host "ROWS     $table  $($b.Rows) -> $($a.Rows)" -ForegroundColor Red; $problems++ }
        elseif ($b.Hash -ne $a.Hash) { Write-Host "CONTENT  $table  same row count ($($b.Rows)) but different values" -ForegroundColor Red; $problems++ }
    }
    foreach ($table in $after.Keys) { if (-not $before.Contains($table)) { Write-Host "added    $table ($($after[$table].Rows) rows)" } }
    $identical = @($before.Keys | Where-Object { $after.Contains($_) -and $before[$_].Rows -eq $after[$_].Rows -and $before[$_].Hash -eq $after[$_].Hash }).Count
    Write-Host "$identical of $($before.Count) pre-existing tables identical; $problems problem(s)."
    if ($problems -gt 0) { exit 1 }
    return
}

if ($DatabaseName -notmatch '^[A-Za-z_][A-Za-z0-9_]{0,62}$') { throw "Invalid database name: '$DatabaseName'" }
if (-not $PgBinDir) {
    $found = Get-ChildItem "$env:ProgramFiles\PostgreSQL\*\bin\psql.exe" -ErrorAction SilentlyContinue |
        Sort-Object { [int]($_.Directory.Parent.Name -replace '\D', '') } -Descending | Select-Object -First 1
    if (-not $found) { throw "psql.exe not found. Pass -PgBinDir." }
    $PgBinDir = $found.DirectoryName
}
$psql = Join-Path $PgBinDir "psql.exe"
$env:PGOPTIONS = "-c default_transaction_read_only=on -c TimeZone=UTC"

function Invoke-ReadOnlyPsql([string[]]$arguments) {
    $previous = $ErrorActionPreference; $ErrorActionPreference = "Continue"
    try {
        $output = & $psql -X -q -A -t -F '|' -h $DbHost -p $DbPort -U $PgUser -d $DatabaseName @arguments 2>&1 | ForEach-Object { "$_" }
        $code = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previous }
    if ($code -ne 0) { throw "psql failed (exit $code): $($output -join ' ')" }
    return $output
}

# 1. Which columns to hash.
if ($ColumnMapFile) {
    $columnMap = @(Get-Content -LiteralPath $ColumnMapFile | Where-Object { $_.Trim() })
} else {
    $columnMap = @(Invoke-ReadOnlyPsql @("-c", @"
select c.table_name || '|' || string_agg(quote_ident(c.column_name), ',' order by c.ordinal_position)
from information_schema.columns c join information_schema.tables t using (table_schema, table_name)
where c.table_schema = 'public' and t.table_type = 'BASE TABLE' and c.table_name <> '__EFMigrationsHistory'
group by c.table_name order by c.table_name
"@))
}
if ($SaveColumnMap) { $columnMap | Set-Content -LiteralPath $SaveColumnMap -Encoding ascii }

# 2. One hash per table. Rows are rendered column by column, sorted, and hashed together, so row order does not matter.
$statements = foreach ($entry in $columnMap) {
    $table, $columns = $entry.Split('|', 2)
    if ($table -notmatch '^[A-Za-z_][A-Za-z0-9_]*$') { throw "Unexpected table name in column map: $table" }
    $expression = ($columns.Split(',') | ForEach-Object { "quote_nullable($_::text)" }) -join ", "
    "select '$table', count(*), md5(coalesce(string_agg(r, E'\n' order by r), '')) from (select concat_ws(E'\x1f', $expression) as r from public.""$table"") s;"
}
$sqlFile = [IO.Path]::GetTempFileName()
try {
    Set-Content -LiteralPath $sqlFile -Value $statements -Encoding ascii
    $result = @(Invoke-ReadOnlyPsql @("-f", $sqlFile))
} finally { Remove-Item -LiteralPath $sqlFile -Force -ErrorAction SilentlyContinue }

if ($OutFile) { $result | Set-Content -LiteralPath $OutFile -Encoding ascii; Write-Host "Fingerprint of $($result.Count) tables written to $OutFile" }
else { $result }
