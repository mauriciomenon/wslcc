#Requires -Version 5.1
# Runs the checks of the repository: the language tables and the unit tests of WSLCC.Core.
# Usage: .\scripts\test.ps1 [-Platform x64|arm64]
# Exit code 0 when every check passes. Runs in Windows PowerShell 5.1 and PowerShell 7.
param(
    [ValidateSet("x64", "arm64")]
    [string]$Platform = "x64"
)

$ErrorActionPreference = "Stop"

$root = Split-Path $PSScriptRoot -Parent
$tests = Join-Path $root "tests\WSLCC.Core.Tests\WSLCC.Core.Tests.csproj"

Write-Host "==> check-localization"
& (Join-Path $PSScriptRoot "check-localization.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# WSLCC.Core needs the Microsoft.WSL.Containers package, which only the local feed provides.
& (Join-Path $PSScriptRoot "fetch-wslc-sdk.ps1")
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Write-Host "==> WSLCC.Core.Tests ($Platform)"
dotnet run --project $tests -c Release -p:Platform=$Platform -p:RuntimeIdentifier=win-$Platform
exit $LASTEXITCODE
