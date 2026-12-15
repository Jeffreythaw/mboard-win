#!/bin/bash
# Builds MBoard's offline rewrite engine: a static llama.cpp llama-completion binary
# pinned to a reviewed release tarball (CPU; no CUDA).
set -euo pipefail
out="${1:?Provide absolute output path}"
[[ "$out" = /* ]] || { echo "Output must be absolute"; exit 2; }
cmake_bin="${CMAKE:-cmake}"
tag="v1.1.1"
sha="fc070bab744397dba8bff7caf1b14346ff6305418da6a456ac5b74e293e4ed7b"
work="$(mktemp -d "${TMPDIR:-/tmp}/mboard-rewrite.XXXXXX")"
trap 'rm -rf "$work"' EXIT
cd "$work"
curl --fail --silent --show-error --location --proto '=https' "https://codeload.github.com/ggml-org/llama.cpp/tar.gz/refs/tags/$tag" -o llama.tar.gz
printf '%s  llama.tar.gz\n' "$sha" | sha256sum -c -
tar -xzf llama.tar.gz
src="llama.cpp-${tag#v}"
[[ -d "$src" ]] || src="$(find . -maxdepth 1 -type d -name 'llama.cpp-*' | head -1)"
"$cmake_bin" -S "$src" -B build -DCMAKE_BUILD_TYPE=Release \
  -DBUILD_SHARED_LIBS=OFF -DGGML_NATIVE=OFF \
  -DLLAMA_CURL=OFF -DLLAMA_OPENSSL=OFF -DLLAMA_BUILD_TESTS=OFF -DLLAMA_BUILD_EXAMPLES=OFF \
  -DLLAMA_BUILD_SERVER=OFF -DLLAMA_BUILD_TOOLS=ON
"$cmake_bin" --build build --target llama-completion --parallel "$(nproc 2>/dev/null || echo 4)"
install -m 0755 build/bin/llama-completion "$out"
