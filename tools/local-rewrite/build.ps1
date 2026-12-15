# Builds MBoard's offline rewrite engine: static llama.cpp llama-completion (CPU).
param(
    [Parameter(Mandatory = $true)][string]$OutPath
)
$ErrorActionPreference = "Stop"
$tag = "v1.1.1"
$sha = "fc070bab744397dba8bff7caf1b14346ff6305418da6a456ac5b74e293e4ed7b"
$work = Join-Path ([System.IO.Path]::GetTempPath()) ("mboard-rewrite-" + [guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Force -Path $work | Out-Null
try {
    $tarball = Join-Path $work "llama.tar.gz"
    $url = "https://codeload.github.com/ggml-org/llama.cpp/tar.gz/refs/tags/$tag"
    Write-Host "Downloading llama.cpp $tag…"
    Invoke-WebRequest -Uri $url -OutFile $tarball -UseBasicParsing
    $actual = (Get-FileHash -Algorithm SHA256 $tarball).Hash.ToLower()
    if ($actual -ne $sha) { throw "llama.cpp tarball SHA mismatch: $actual" }
    tar -xzf $tarball -C $work
    $src = Get-ChildItem $work -Directory | Where-Object { $_.Name -like "llama.cpp-*" } | Select-Object -First 1
    if (-not $src) { throw "llama.cpp source folder missing after extract" }
    $build = Join-Path $work "build"
    cmake -S $src.FullName -B $build -A x64 `
        -DCMAKE_BUILD_TYPE=Release `
        -DBUILD_SHARED_LIBS=OFF `
        -DGGML_NATIVE=OFF `
        -DLLAMA_CURL=OFF `
        -DLLAMA_OPENSSL=OFF `
        -DLLAMA_BUILD_TESTS=OFF `
        -DLLAMA_BUILD_EXAMPLES=OFF `
        -DLLAMA_BUILD_SERVER=OFF `
        -DLLAMA_BUILD_TOOLS=ON
    cmake --build $build --config Release --target llama-completion --parallel 8
    $bin = Join-Path $build "bin\Release\llama-completion.exe"
    if (-not (Test-Path $bin)) {
        $bin = Join-Path $build "bin\llama-completion.exe"
    }
    if (-not (Test-Path $bin)) { throw "llama-completion.exe not found under $build" }
    $dir = Split-Path -Parent $OutPath
    if ($dir) { New-Item -ItemType Directory -Force -Path $dir | Out-Null }
    Copy-Item $bin $OutPath -Force
    Write-Host "Wrote $OutPath"
}
finally {
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
