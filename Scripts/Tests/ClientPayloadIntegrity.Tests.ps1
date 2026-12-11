$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot '..\Deployment\Scripts\ReleasePreflight.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Join-Path ([IO.Path]::GetTempPath()) ('gcms-payload-test-' + [Guid]::NewGuid().ToString('N'))
$client = Join-Path $root 'client'
$zip = Join-Path $root 'payload.zip'
try {
    foreach ($path in @('Agent/GamingCafe.ClientAgent.exe', 'LockScreen/GamingCafe.LockScreen.exe',
        'LockScreen/GamingCafe.LockScreen.dll', 'Scripts/Install-ClientSuite.ps1',
        'Scripts/Apply-LockScreenHardening.ps1', 'Configuration/agent_config.template.json')) {
        $file = Join-Path $client $path
        New-Item -ItemType Directory -Path (Split-Path -Parent $file) -Force | Out-Null
        [IO.File]::WriteAllText($file, $path)
    }
    [IO.Compression.ZipFile]::CreateFromDirectory($client, $zip)
    Assert-ClientPayloadMatchesPublishedFiles -ZipPath $zip -ClientRoot $client
    [IO.File]::WriteAllText((Join-Path $client 'Agent/GamingCafe.ClientAgent.exe'), 'changed')
    $rejected = $false
    try { Assert-ClientPayloadMatchesPublishedFiles -ZipPath $zip -ClientRoot $client } catch { $rejected = $_.Exception.Message -match 'hash mismatch' }
    if (-not $rejected) { throw 'Modified published payload was not rejected.' }
    [IO.File]::WriteAllText((Join-Path $client 'Agent/GamingCafe.ClientAgent.exe'), 'Agent/GamingCafe.ClientAgent.exe')
    $archive = [IO.Compression.ZipFile]::Open($zip, [IO.Compression.ZipArchiveMode]::Update)
    try { $null = $archive.CreateEntry('unexpected.txt') } finally { $archive.Dispose() }
    $rejected = $false
    try { Assert-ClientPayloadMatchesPublishedFiles -ZipPath $zip -ClientRoot $client } catch { $rejected = $_.Exception.Message -match 'Unexpected' }
    if (-not $rejected) { throw 'Unexpected payload entry was not rejected.' }
    Write-Host 'PASS: payload matches published files; changed and extra entries are rejected.'
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
