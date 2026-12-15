# The release preflight's list of required migrations must match the migrations the Backend really compiles (no build needed).
#
# Build-ProductionRelease.ps1 runs `dotnet ef migrations script` and then Test-ReleaseMigrationSql, which insists on an exact, ordered
# list of migration ids. That list once stayed at 18 entries while the Backend grew to 24 migrations, so every release build stopped at
# "Offline EF SQL must contain exactly 18 migration history entries. Found 24." after minutes of publishing, and nothing in the test
# suites noticed because only a full build runs that check. This compares the list with the [Migration] attributes in the sources
# (less the optional membership migration the project file compiles out), and runs the SQL check on a stand-in script so that the
# count, order, DDL and trailing-content rules are exercised without building anything.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
. (Join-Path $repoRoot 'Scripts\Deployment\Scripts\ReleasePreflight.ps1')

function Assert-True([bool]$Condition, [string]$Name) {
    if (-not $Condition) { throw "FAILED: $Name" }
    Write-Host "PASS $Name"
}

# --- the list against the sources -------------------------------------------------------------------------------------------------
$migrationDirectory = Join-Path $repoRoot 'Backend\Data\Migrations'
$projectText = [IO.File]::ReadAllText((Join-Path $repoRoot 'Backend\GamingCafe.Api.csproj'))
$optionalGroup = [regex]::Match($projectText, '(?s)<ItemGroup Condition="''\$\(EnableExperimentalMembership\)'' != ''true''">(.*?)</ItemGroup>')
Assert-True $optionalGroup.Success 'the project file has the group that compiles the optional membership migration out'
$compiledOut = @([regex]::Matches($optionalGroup.Groups[1].Value, '<Compile Remove="Data\\Migrations\\([^"\\]+\.cs)"') | ForEach-Object { $_.Groups[1].Value })
Assert-True ($compiledOut.Count -ge 1) 'at least one migration is compiled out by default'

$sourceIds = New-Object System.Collections.Generic.List[string]
foreach ($file in Get-ChildItem -LiteralPath $migrationDirectory -Filter '*.cs' -File) {
    if ($compiledOut -contains $file.Name) { continue }
    foreach ($m in [regex]::Matches([IO.File]::ReadAllText($file.FullName), '\[Migration\("([^"]+)"\)\]')) { $sourceIds.Add($m.Groups[1].Value) }
}
$expected = @($sourceIds | Sort-Object { $_ } -CaseSensitive)
$required = @(Get-RequiredReleaseMigrationIds)
Assert-True ($expected.Count -ge 24) "the migration sources declare $($expected.Count) compiled migrations"
Assert-True ($required.Count -eq $expected.Count) "the preflight lists $($required.Count) migrations and the sources compile $($expected.Count)"
$missing = @($expected | Where-Object { $required -cnotcontains $_ })
$unknown = @($required | Where-Object { $expected -cnotcontains $_ })
Assert-True ($missing.Count -eq 0) ("no compiled migration is missing from the preflight list" + $(if ($missing.Count) { ': ' + ($missing -join ', ') } else { '' }))
Assert-True ($unknown.Count -eq 0) ("the preflight lists no migration that is not compiled" + $(if ($unknown.Count) { ': ' + ($unknown -join ', ') } else { '' }))
$sameOrder = $true
for ($i = 0; $i -lt $expected.Count; $i++) { if ($required[$i] -cne $expected[$i]) { $sameOrder = $false } }
Assert-True $sameOrder 'the preflight list is in the ordinal order in which EF applies migrations'
Assert-True (@($required | Select-Object -Unique).Count -eq $required.Count) 'the preflight list has no duplicates'

# --- the SQL check on a stand-in script ---------------------------------------------------------------------------------------------
$temp = Join-Path ([IO.Path]::GetTempPath()) ('gcms_migsql_' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $temp | Out-Null
try {
    $ddl = @(
        'CREATE TABLE IF NOT EXISTS notification_outbox (id uuid); ALTER TABLE devices ADD COLUMN IF NOT EXISTS desired_kiosk_state text;',
        'CREATE TABLE branches (id uuid);',
        'CREATE TABLE IF NOT EXISTS pricing_quotes (id uuid);',
        'CREATE TABLE stations (id uuid); ALTER TABLE devices ADD COLUMN station_id uuid; CREATE TRIGGER trg_devices_sync_station BEFORE UPDATE ON devices;',
        'ALTER TABLE devices ADD COLUMN enrollment_revision integer;'
    )
    function New-StandInSql([string[]]$Ids, [string]$Tail = "COMMIT;`n", [string[]]$Ddl = $ddl) {
        $sb = New-Object System.Text.StringBuilder
        [void]$sb.Append("START TRANSACTION;`n")
        for ($i = 0; $i -lt $Ids.Count; $i++) {
            if ($i -lt $Ddl.Count) { [void]$sb.Append($Ddl[$i] + "`n") }
            [void]$sb.Append("INSERT INTO ""__EFMigrationsHistory"" (""MigrationId"", ""ProductVersion"")`nVALUES ('$($Ids[$i])', '10.0.4');`n")
        }
        [void]$sb.Append($Tail)
        $sb.ToString()
    }
    function Invoke-SqlCheck([string]$Sql) {
        $path = Join-Path $temp ([guid]::NewGuid().ToString('N') + '.sql')
        [IO.File]::WriteAllText($path, $Sql)
        try { $result = @(Test-ReleaseMigrationSql -SqlPath $path); return @{ Error = $null; Result = $result } }
        catch { return @{ Error = $_.Exception.Message; Result = @() } }
    }

    $ok = Invoke-SqlCheck (New-StandInSql $required)
    Assert-True ($null -eq $ok.Error) ("a complete, ordered script is accepted" + $(if ($ok.Error) { ': ' + $ok.Error } else { '' }))
    Assert-True ($ok.Result.Count -eq $required.Count -and $ok.Result[0] -ceq $required[0] -and $ok.Result[-1] -ceq $required[-1]) 'the accepted script returns the migration order for the manifest'

    $short = Invoke-SqlCheck (New-StandInSql $required[0..($required.Count - 2)])
    Assert-True ($short.Error -and $short.Error -like "*exactly $($required.Count) migration history entries. Found $($required.Count - 1)*") 'a script that is one migration short is rejected with both counts'

    $long = Invoke-SqlCheck (New-StandInSql ($required + @('29990101000000_Unexpected')))
    Assert-True ($long.Error -and $long.Error -like "*Found $($required.Count + 1)*") 'a script with an extra migration is rejected'

    $swapped = @($required); $a = $swapped[15]; $swapped[15] = $swapped[16]; $swapped[16] = $a
    $order = Invoke-SqlCheck (New-StandInSql $swapped)
    Assert-True ($order.Error -and $order.Error -like '*order differs at position 16*') 'two migrations that share a timestamp but are applied in the wrong order are rejected'

    $noDdl = Invoke-SqlCheck (New-StandInSql $required -Ddl @('CREATE TABLE IF NOT EXISTS notification_outbox (id uuid);', $ddl[1], $ddl[2], $ddl[3], $ddl[4]))
    Assert-True ($noDdl.Error -and $noDdl.Error -like '*desired_kiosk_state*') 'a script whose first migration lacks its DDL is rejected'

    $trail = Invoke-SqlCheck (New-StandInSql $required -Tail "COMMIT;`nDROP TABLE devices;`n")
    Assert-True ($trail.Error -and $trail.Error -like '*trailing content*') 'a script with statements after the final COMMIT is rejected'

    $noCommit = Invoke-SqlCheck (New-StandInSql $required -Tail '')
    Assert-True ($null -ne $noCommit.Error) 'a script without the final COMMIT is rejected'
}
finally {
    Remove-Item -LiteralPath $temp -Recurse -Force -ErrorAction SilentlyContinue
}

$bytes = [IO.File]::ReadAllBytes((Join-Path $repoRoot 'Scripts\Deployment\Scripts\ReleasePreflight.ps1'))
Assert-True (@($bytes | Where-Object { $_ -gt 127 }).Count -eq 0) 'ReleasePreflight.ps1 is ASCII only (Windows PowerShell 5.1 reads a script without a byte-order mark as ANSI)'
Write-Host 'ReleaseMigrationList tests complete.'
