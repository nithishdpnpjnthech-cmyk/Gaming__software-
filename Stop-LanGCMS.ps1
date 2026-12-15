<# Stops only the processes recorded by Start-LanGCMS.ps1 (PID reuse protected). The Backend Windows service is not touched. #>
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'Scripts\Tools\Dev\GcmsDevHelpers.ps1')
Stop-GcmsRecordedProcesses -StateFile (Join-Path $PSScriptRoot '.local\gcms-lan-processes.json')
