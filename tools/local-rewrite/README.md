# Local Rewrite engine (Windows)

AI Writing (Improve / Adjust Tone / Reply) picks an offline engine in this order:

1. `mboard-local-rewriter.exe`: llama.cpp v1.1.1 `llama-completion`, built static for CPU by `build.ps1` / `build.sh`
   (tarball pinned by SHA-256), shipped next to `MBoard.Server.exe` under `Helpers\`. It runs Qwen3-4B-Instruct-2507
   Q4_K_M (Apache 2.0, unsloth GGUF at revision a06e946, 2,497,281,120 bytes, SHA-256 3605803b…e597),
   downloaded from tray → **Local Models** into `%LOCALAPPDATA%\MBoard\LocalModels\qwen3-4b-instruct-2507-q4km`.
   The model runs in a separate process with JSON-schema constrained output, a 120 s timeout and no network.
2. Ollama on `127.0.0.1:11434` with `qwen3:4b-instruct-2507-q4_K_M`, only if it answers.

Every engine's output passes the same fact/qualifier checks before a preview is shown.
Do **not** commit the multi-GB GGUF; tests use `ReadyOverride` / process stubs.

## Build

```powershell
powershell -File tools/local-rewrite/build.ps1 -OutPath "$PWD\build\dist\Helpers\mboard-local-rewriter.exe"
```

```bash
./tools/local-rewrite/build.sh /abs/path/to/mboard-local-rewriter
```

CI copies the helper under `Helpers\`. A hand-built copy under `%LOCALAPPDATA%\MBoard\LocalModels\mboard-local-rewriter.exe` is used if the bundled one is missing.

Licences: llama.cpp (MIT, `llama.cpp-LICENSE.txt`), nlohmann/json (MIT, `nlohmann-json-LICENSE.txt`), Qwen3 (Apache 2.0).
