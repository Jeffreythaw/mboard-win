# Build mboard-local-translator.exe for Windows (MSVC + CMake).
param(
  [Parameter(Mandatory = $true)]
  [string]$OutPath
)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$build = Join-Path $here "..\..\build\local-translator"
cmake -S $here -B $build -A x64 -DCMAKE_BUILD_TYPE=Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
cmake --build $build --config Release --parallel
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$built = Join-Path $build "Release\mboard-local-translator.exe"
if (-not (Test-Path $built)) { $built = Join-Path $build "mboard-local-translator.exe" }
New-Item -ItemType Directory -Force -Path (Split-Path -Parent $OutPath) | Out-Null
Copy-Item $built $OutPath -Force
Write-Host "Wrote $OutPath"
