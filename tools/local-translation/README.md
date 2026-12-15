# Local English–Myanmar translation (Windows)

Tray → **Local Models** manages the 424 MB model and the target language. Use **Ctrl+Alt+L** after selecting text; review the preview before replacing (Tab). This route does not consult the AI provider; only the explicit Download action uses the network. English and Myanmar only. Short lines work best. The preview rejects changes to detected numbers, reference codes and weekdays.

Native translator logic originates from the original MBoard core (see `upstream-mboard-license.txt`) commit `9bb47192f8fc81591be58f8fb1d3d03099c5a5bb` (MIT); the CLI matches MBoard Mac. SentencePiece v0.2.1 is Apache 2.0 (`sentencepiece-LICENSE.txt`). Model: freococo/MyanmarTranslator-210M-Pro, Apache 2.0, pinned release `a54829110fb5e663fadd427c13270fde8636060c`.

## Build

```powershell
powershell -File tools/local-translation/build.ps1 -OutPath "$PWD\build\dist\Helpers\mboard-local-translator.exe"
```

Or:

```bash
./tools/local-translation/build.sh /abs/path/to/mboard-local-translator
```

CI copies the helper next to `MBoard.Server.exe` under `Helpers\`. A hand-built copy under `%LOCALAPPDATA%\MBoard\LocalModels\mboard-local-translator.exe` is used if the bundled one is missing. Model weights and tokenizer are SHA-256 verified before activation.
