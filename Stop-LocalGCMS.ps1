<# Stops only the processes recorded by Start-LocalGCMS.ps1 (PID reuse protected). #>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Scripts\Tools\Dev\GcmsDevHelpers.ps1')
Stop-GcmsRecordedProcesses -StateFile (Join-Path $PSScriptRoot '.local\gcms-local-processes.json')
