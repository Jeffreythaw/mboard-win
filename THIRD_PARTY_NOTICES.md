# Third-party notices

MBoard for Windows is MIT licensed (see [LICENSE](LICENSE)). It includes the following components.

## Shipped with MBoard

| Component | Use | License | Notice |
|---|---|---|---|
| Original MBoard core (see [LICENSE](LICENSE) for the author and source) | Burmese composition, completion and dictionary engine | MIT | [LICENSE](LICENSE) |
| ICU Burmese word-break dictionary | Burmese word list | Unicode / ICU license | [resources/BurmeseWords-LICENSE.txt](resources/BurmeseWords-LICENSE.txt) |
| [myWord](https://github.com/ye-kyaw-thu/myWord) by Ye Kyaw Thu | Burmese word frequencies | MIT | Bundled frequency table used by suggestion ranking |
| Masterpiece Yay Chan Zin font | Suggestion bar font | See the font's own terms; no licence file is included in this repository yet | `resources/MasterpieceYayChanZin.ttf` |

## Local Translate (bundled helper + on-demand model)

| Component | Use | License | Notice |
|---|---|---|---|
| SentencePiece v0.2.1 | Tokenizer inside `mboard-local-translator.exe` | Apache 2.0 | [tools/local-translation/sentencepiece-LICENSE.txt](tools/local-translation/sentencepiece-LICENSE.txt) |
| Upstream MBoard translator core | Native EN↔MM inference | MIT | [tools/local-translation/upstream-mboard-license.txt](tools/local-translation/upstream-mboard-license.txt) |
| [freococo/MyanmarTranslator-210M-Pro](https://huggingface.co/freococo/MyanmarTranslator-210M-Pro) (pinned `a548291…`) | On-demand ~424 MB model under `%LOCALAPPDATA%\MBoard\LocalModels\` | Apache 2.0 | Downloaded only from tray → Local Models; SHA-256 verified before use |

## AI Writing (bundled helper + on-demand model)

| Component | Use | License | Notice |
|---|---|---|---|
| [llama.cpp](https://github.com/ggml-org/llama.cpp) v1.1.1 (`llama-completion`) | Offline rewrite helper `mboard-local-rewriter.exe` | MIT | [tools/local-rewrite/llama.cpp-LICENSE.txt](tools/local-rewrite/llama.cpp-LICENSE.txt); includes nlohmann/json (MIT, [nlohmann-json-LICENSE.txt](tools/local-rewrite/nlohmann-json-LICENSE.txt)) |
| [Qwen3-4B-Instruct-2507 GGUF Q4_K_M](https://huggingface.co/unsloth/Qwen3-4B-Instruct-2507-GGUF) (Qwen3 © Alibaba Cloud, GGUF by Unsloth) | AI Writing panel (~2.5 GB) | Apache 2.0 | revision `a06e946bb6b655725eafa393f4a9745d460374c9`, SHA-256 `3605803b…e597`; downloaded only from tray → Local Models |
| Ollama (user-installed) | Optional fallback engine on `127.0.0.1:11434` | Ollama’s own terms | Used only if already running with `qwen3:4b-instruct-2507-q4_K_M` |

## Network services (optional / on request)

| Service | Use | Notes |
|---|---|---|
| GitHub Releases API | Update check | No typed text |
| Google Gemini / OpenAI-compatible endpoint you configure | Optional cloud AI | Only after you add an API key; provider terms apply |
