#!/usr/bin/env bash
# Build mboard-local-translator (Linux/macOS or MinGW). On Windows CI prefer build.ps1 / CMake.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
out="${1:?Provide absolute output path for mboard-local-translator}"
[[ "$out" = /* ]] || { echo "Output must be absolute"; exit 2; }
build="${here}/../../build/local-translator"
cmake -S "$here" -B "$build" -DCMAKE_BUILD_TYPE=Release
cmake --build "$build" --config Release --parallel
built="$build/mboard-local-translator"
[[ -f "$built" ]] || built="$build/Release/mboard-local-translator.exe"
[[ -f "$built" ]] || built="$build/mboard-local-translator.exe"
mkdir -p "$(dirname "$out")"
cp "$built" "$out"
echo "Wrote $out"
