#requires -Version 5.1
# No firmware, APIC ID, CCD or BIOS numbering is implied by these OS indices.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT' -or -not [Environment]::Is64BitProcess) {
    throw 'Run this probe in 64-bit PowerShell on Windows.'
}
if (-not ('TayaGioc.Probes.CpuTopology' -as [type])) {
    $source = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'CpuTopology.cs')
    Add-Type -TypeDefinition $source
}
$layout = [TayaGioc.Probes.CpuTopology]::Read()
[ordered]@{
    source = 'GetSystemCpuSetInformation + GetLogicalProcessorInformationEx'
    physicalCores = $layout.Length
    logicalCount = [int]($layout | ForEach-Object { $_.LogicalProcessors.Length } | Measure-Object -Sum).Sum
    biosCoreMapping = 'not_verified'
    cores = $layout
} | ConvertTo-Json -Depth 5 -Compress
