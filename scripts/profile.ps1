<#
  Measures what ZERO//SIGNAL costs while running: CPU per process (as a share of one core and
  of the whole machine) and private memory, for the host and each WebView2 process.

  Usage:  powershell -ExecutionPolicy Bypass -File scripts\profile.ps1 [-Seconds 15] [-AppArgs '--design','b']
  Start music in Apple Music first if you want the "playing" figures.
#>
param([int]$Seconds = 15, [string[]]$AppArgs = @(), [int]$Warmup = 12)
$root = Split-Path $PSScriptRoot -Parent
$exe = Get-ChildItem "$root\src\ZeroSignal\bin\Release" -Recurse -Filter ZeroSignal.exe | Select-Object -First 1 -Expand FullName
if (-not $exe) { throw 'Build the app first (dotnet build -c Release).' }
$p = Start-Process -FilePath $exe -ArgumentList $AppArgs -PassThru
Start-Sleep $Warmup
$procs = Get-CimInstance Win32_Process | Where-Object { $_.ProcessId -eq $p.Id -or ($_.Name -eq 'msedgewebview2.exe' -and $_.CommandLine -match 'ZeroSignal') }
$before = @{}; foreach ($q in $procs) { $before[$q.ProcessId] = (Get-Process -Id $q.ProcessId).TotalProcessorTime.TotalMilliseconds }
Start-Sleep $Seconds
$cores = [Environment]::ProcessorCount; $totalCpu = 0; $totalMem = 0
foreach ($q in $procs) {
    $g = Get-Process -Id $q.ProcessId -ErrorAction SilentlyContinue; if (-not $g) { continue }
    $type = if ($q.Name -eq 'ZeroSignal.exe') { 'host (.NET + projectM)' } elseif ($q.CommandLine -match '--type=([a-z-]+)') { 'webview ' + $Matches[1] } else { 'webview browser' }
    $cpu = ($g.TotalProcessorTime.TotalMilliseconds - $before[$q.ProcessId]) / ($Seconds * 10)
    $totalCpu += $cpu; $totalMem += $g.PrivateMemorySize64
    '{0,-28} {1,6:N1}% of one core   private {2,4:N0} MB' -f $type, $cpu, ($g.PrivateMemorySize64 / 1MB)
}
'{0,-28} {1,6:N1}% of one core = {2:N2}% of this {3}-thread machine   private {4:N0} MB' -f 'TOTAL', $totalCpu, ($totalCpu / $cores), $cores, ($totalMem / 1MB)
$p.CloseMainWindow() | Out-Null
if (-not $p.WaitForExit(8000)) { $p.Kill() }
