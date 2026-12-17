<#
  Downloads the MilkDrop visualization presets and textures that ZERO//SIGNAL plays.

  They come straight from the projectM project's own repositories and are not bundled with
  ZERO//SIGNAL, because the presets were published by their authors without a formal licence
  (see THIRD-PARTY-NOTICES.md). One time, about 115 MB once unpacked. No git required.

    Right-click > Run with PowerShell, or:
    powershell -ExecutionPolicy Bypass -File Get-Presets.ps1
#>
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# Next to ZeroSignal.exe in a release; at the repository root when run from scripts\.
$base = if (Test-Path (Join-Path $PSScriptRoot 'ZeroSignal.exe')) { $PSScriptRoot } else { Split-Path $PSScriptRoot -Parent }
$dest = Join-Path $base 'presets'
New-Item -ItemType Directory -Force $dest | Out-Null

$packs = @(
    @{ Name = 'cream-of-the-crop'; Repo = 'presets-cream-of-the-crop' },
    @{ Name = 'textures';          Repo = 'presets-milkdrop-texture-pack' }
)
foreach ($p in $packs) {
    $target = Join-Path $dest $p.Name
    if (Test-Path $target) { Write-Host "$($p.Name): already present"; continue }
    Write-Host "$($p.Name): downloading..."
    $zip = Join-Path $dest "$($p.Name).zip"
    $tmp = Join-Path $dest "$($p.Name).tmp"
    Invoke-WebRequest "https://github.com/projectM-visualizer/$($p.Repo)/archive/refs/heads/master.zip" -OutFile $zip -UseBasicParsing
    Expand-Archive $zip -DestinationPath $tmp -Force
    Move-Item (Get-ChildItem $tmp -Directory | Select-Object -First 1).FullName $target
    Remove-Item $zip, $tmp -Recurse -Force
}
$count = (Get-ChildItem (Join-Path $dest 'cream-of-the-crop') -Recurse -Filter *.milk).Count
Write-Host "Done. $count presets in $dest"
