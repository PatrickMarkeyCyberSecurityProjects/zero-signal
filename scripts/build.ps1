<#
  One-step build. Fetches or builds whatever is missing, then publishes the app.

    powershell -ExecutionPolicy Bypass -File scripts\build.ps1                 # -> dist\ZeroSignal (working build)
    powershell -ExecutionPolicy Bypass -File scripts\build.ps1 -Release 1.0.0  # -> release\ZeroSignal-v1.0.0 (kept)

  Requirements: .NET SDK, git, and (first run only) Visual Studio with the C++ desktop workload
  to compile libprojectM. The WebView2 runtime ships with Windows 11.
#>
param([string]$Release = '')
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (-not (Test-Path "$root\native\projectm\bin\projectM-4.dll")) { & "$PSScriptRoot\build-projectm.ps1" }
if (-not (Test-Path "$root\presets\cream-of-the-crop")) { & "$PSScriptRoot\Get-Presets.ps1" }
$out = if ($Release) { "$root\release\ZeroSignal-v$Release" } else { "$root\dist\ZeroSignal" }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
dotnet publish "$root\src\ZeroSignal\ZeroSignal.csproj" -c Release -o $out --nologo -v q
if ($LASTEXITCODE) { throw 'dotnet publish failed' }
Write-Host "Built: $out\ZeroSignal.exe"
