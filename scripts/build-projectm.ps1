<#
  Builds libprojectM (the real MilkDrop-compatible engine, LGPL-2.1) from a pinned
  release tag and installs the shared libraries, headers and licence into native\projectm.

  Requirements: Visual Studio with the C++ desktop workload (provides MSVC, CMake, Ninja, vcpkg) and git.
  The only third-party build dependency is GLEW (BSD/MIT), which vcpkg fetches. It is shipped as glew32.dll
  because projectM 4.1 expects the host application to initialise the same GLEW instance it uses.

  Usage:  powershell -ExecutionPolicy Bypass -File scripts\build-projectm.ps1
#>
param(
    [string]$Tag = 'v4.1.8',
    [switch]$Clean,
    # The toolchain embeds the build folder's path inside glew32.dll. When the binaries will be
    # published, pass a neutral folder here so no personal folder name ends up inside them.
    [string]$BuildRoot = ''
)
$ErrorActionPreference = 'Stop'

$root = Split-Path $PSScriptRoot -Parent
$deps = Join-Path $root '.deps'
$src  = Join-Path $deps 'projectm-src'
$bld  = if ($BuildRoot) { Join-Path $BuildRoot 'projectm-build' } else { Join-Path $deps 'projectm-build' }
# With a neutral build folder, skip vcpkg's binary cache so GLEW is really rebuilt there.
$cache = if ($BuildRoot) { 'set VCPKG_BINARY_SOURCES=clear' } else { 'rem using the default vcpkg binary cache' }
$out  = Join-Path $root 'native\projectm'

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (-not (Test-Path $vswhere)) { throw 'Visual Studio (vswhere.exe) not found.' }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'No Visual Studio installation with the C++ x64 toolset was found.' }

$vcvars    = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$cmakeDir  = Join-Path $vs 'Common7\IDE\CommonExtensions\Microsoft\CMake'
$cmake     = Join-Path $cmakeDir 'CMake\bin\cmake.exe'
$ninja     = Join-Path $cmakeDir 'Ninja\ninja.exe'
$toolchain = Join-Path $vs 'VC\vcpkg\scripts\buildsystems\vcpkg.cmake'
foreach ($p in $vcvars, $cmake, $ninja, $toolchain) { if (-not (Test-Path $p)) { throw "Missing build tool: $p" } }

New-Item -ItemType Directory -Force $deps | Out-Null
if (-not (Test-Path $src)) {
    git clone --depth 1 --branch $Tag --recurse-submodules --shallow-submodules https://github.com/projectM-visualizer/projectm $src
    if ($LASTEXITCODE) { throw 'git clone failed' }
}
if ($Clean -and (Test-Path $bld)) { Remove-Item -Recurse -Force $bld }

# A .cmd file avoids nested-quote problems with paths that contain spaces.
$cmd = Join-Path $deps 'build-projectm.cmd'
@"
@echo off
call "$vcvars" >nul || exit /b 1
$cache
"$cmake" -G Ninja -S "$src" -B "$bld" ^
  -DCMAKE_BUILD_TYPE=Release ^
  -DCMAKE_MAKE_PROGRAM="$ninja" ^
  -DCMAKE_TOOLCHAIN_FILE="$toolchain" ^
  -DVCPKG_TARGET_TRIPLET=x64-windows ^
  -DVCPKG_MANIFEST_NO_DEFAULT_FEATURES=ON ^
  -DENABLE_SYSTEM_GLM=OFF ^
  -DENABLE_SYSTEM_PROJECTM_EVAL=OFF ^
  -DENABLE_PLAYLIST=ON ^
  -DENABLE_SDL_UI=OFF ^
  -DBUILD_TESTING=OFF ^
  -DBUILD_SHARED_LIBS=ON ^
  -DCMAKE_INSTALL_PREFIX="$out" || exit /b 1
"$cmake" --build "$bld" --config Release || exit /b 1
"$cmake" --install "$bld" --config Release || exit /b 1
"@ | Set-Content -Encoding ascii $cmd

& cmd.exe /c "`"$cmd`""
if ($LASTEXITCODE) { throw "projectM build failed with exit code $LASTEXITCODE" }

$vcpkgOut = Join-Path $bld 'vcpkg_installed\x64-windows'
Copy-Item (Join-Path $vcpkgOut 'bin\glew32.dll') (Join-Path $out 'bin') -Force
Copy-Item (Join-Path $vcpkgOut 'share\glew\copyright') (Join-Path $out 'LICENSE-GLEW.txt') -Force
Copy-Item (Join-Path $src 'LICENSE.txt') (Join-Path $out 'LICENSE-projectM-LGPL-2.1.txt') -Force
$commit = (git -C $src rev-parse HEAD)
"libprojectM $Tag ($commit)`nSource: https://github.com/projectM-visualizer/projectm`nLicence: LGPL-2.1 (see LICENSE-projectM-LGPL-2.1.txt). Built unmodified by scripts/build-projectm.ps1 and linked dynamically." |
    Set-Content -Encoding utf8 (Join-Path $out 'SOURCE.txt')

Get-ChildItem (Join-Path $out 'bin') -Filter *.dll | Select-Object Name, Length
