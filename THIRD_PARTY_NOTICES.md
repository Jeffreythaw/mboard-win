# Third-party notices

MBoard for Windows is MIT licensed (see [LICENSE](LICENSE)). It includes the following components.

## Shipped with MBoard

| Component | Use | License | Notice |
|---|---|---|---|
| Original MBoard core (see [LICENSE](LICENSE) for the author and source) | Burmese composition, completion and dictionary engine | MIT | [LICENSE](LICENSE) |
| ICU Burmese word-break dictionary | Burmese word list | Unicode / ICU license | [resources/BurmeseWords-LICENSE.txt](resources/BurmeseWords-LICENSE.txt) |
| [myWord](https://github.com/ye-kyaw-thu/myWord) by Ye Kyaw Thu | Burmese word frequencies | MIT | Bundled frequency table used by suggestion ranking |
| Masterpiece Yay Chan Zin font | Suggestion bar font | See the font's own terms; no licence file is included in this repository yet | `resources/MasterpieceYayChanZin.ttf` |

## Not shipped on Windows (yet)

macOS MBoard also downloads or bundles Local Translate / AI Writing helpers (SentencePiece, llama.cpp, MyanmarTranslator, Qwen GGUF). Those are **not** part of the Windows build today. Notices for them will be added when those features ship.

## Network services (optional / on request)

| Service | Use | Notes |
|---|---|---|
| GitHub Releases API | Update check | No typed text |
| Google Gemini / OpenAI-compatible endpoint you configure | Optional cloud AI | Only after you add an API key; provider terms apply |
