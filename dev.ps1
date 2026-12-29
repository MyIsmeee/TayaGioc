#requires -Version 7.4
[CmdletBinding()]
param(
    [ValidateSet('doctor','build','test','publish','run','sample','verify')]
    [string]$Task = 'verify',
    [ValidateSet('Release','Debug')]
    [string]$Configuration = 'Release'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
Push-Location -LiteralPath $PSScriptRoot
try {
    if (-not $IsWindows -or [Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
        throw 'TayaGioc requires Windows x64.'
    }
    $sdk = dotnet --version
    if ($sdk -notmatch '^11\.0\.') { throw "Expected .NET 11 SDK, found $sdk." }
    Write-Host "TayaGioc   SDK $sdk   PowerShell $($PSVersionTable.PSVersion)   $Configuration"
    if ($Task -eq 'doctor') {
        dotnet --info
        dotnet sln TayaGioc.slnx list
        git --version
        return
    }
    $desktop = 'src/TayaGioc.Desktop/TayaGioc.Desktop.csproj'
    $output = Join-Path $PSScriptRoot 'artifacts/win-x64'
    dotnet build TayaGioc.slnx -c $Configuration --nologo
    if ($Task -in 'verify','test','publish') {
        dotnet run --project tests/TayaGioc.Tests -c $Configuration --no-build
        & ./tools/Test-AdviceContract.ps1
    }
    if ($Task -in 'verify','publish') {
        dotnet publish $desktop -c $Configuration --no-build -o $output --nologo
        if ($Task -eq 'verify') {
            & dotnet (Join-Path $output 'TayaGioc.dll') --verify (Join-Path $PSScriptRoot 'artifacts/checks')
            if ($LASTEXITCODE -ne 0) { throw 'Desktop smoke test failed.' }
        }
        Write-Host (Join-Path $output 'TayaGioc.exe')
    }
    if ($Task -in 'run','sample') {
        $mode = if ($Task -eq 'sample') { '--sample' } else { '--live' }
        dotnet run --project $desktop -c $Configuration --no-build -- $mode
    }
} finally {
    Pop-Location
}
