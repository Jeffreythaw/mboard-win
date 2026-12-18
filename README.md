# MBoard for Windows (Hybrid TSF + .NET)

A native Windows 10/11 Burmese (Myanmar Unicode, **Pyidaungsu MM** on US QWERTY) & English Input Method built on **Option A — Hybrid Architecture**:

- **`src/MBoard.TSF/` (C++17 Windows Text Services Framework COM DLL)**: Thin, crash-safe in-process COM DLL (`MBoardTSF.dll`) implementing `ITfTextInputProcessorEx`, `ITfKeyEventSink`, `ITfCompositionSink`, and `ITfEditSession` for true marked-text composition in Microsoft Excel, Word, Chrome, Edge, and Thunderbird.
- **`src/MBoard.Core/` (C# .NET 8 Class Library)**: Cross-platform Pyidaungsu MM keymap (`VK_*`), Myanmar Unicode syllable composition (`BurmeseComposition`), 41k Burmese dictionary + English work/engineering suggestion engine (`SuggestionEngine`), and Named Pipe IPC protocol (`IpcProtocol`).
- **`src/MBoard.Server/` (C# .NET 8 Windows WPF/Tray Host)**: Named Pipe server (`\\.\pipe\MBoardWinEngine`), System Tray (`MM`/`EN`, `Shift+Space` toggle), and host for candidate popup & AI suggestions.
- **`tests/MBoard.Core.Tests/`**: Pyidaungsu MM typing tests (ported from `mboard-mac`), Burmese/English suggestion tests, AI key rotation tests and `KeyboardEngine` tests that simulate a TSF host (Shift handling, Tab/Esc/click, EN mode).

## What's new in 0.7.3

- **AI Personal Learning (opt-in):** learns your writing style from your frequent words (privacy-filtered) about once a day and suggests your own phrases offline. Tray → *AI Personal Learning (opt-in)* / *Refresh AI Style Profile Now*.
- **Myanmar Spelling Corrections (optional):** common Burmese slips offered as the first suggestion.
- Auto calculation works in Myanmar mode too: `၁+၁=` → `၂`.

## What's new in 0.7.2

Mac parity for typing (mboard-mac 0.6.x–0.7.4):

- **English autocorrect as you type** with the Windows spelling dictionary; **Backspace** right after puts your word back. Tray → *Auto-correct Spelling (English)*.
- **Tap-to-correct:** a misspelled word shows the fix first and your spelling in quotes to keep it.
- No suggestions or autocorrect inside **emails, URLs and paths**.
- The suggestion bar **closes on a click outside it or an app switch**.
- **Auto Grammar status** line in the tray menu.

## What's new in 0.7.1

Marketing version **0.7.1**. Replace the **0.7.0** installer.

- **Installer PE `FileVersion`:** setup exe no longer shows `0.0.0.0` in Explorer (Inno `VersionInfoVersion` / `VersionInfoProductVersion` from `AppVersion`; CI asserts).
- **Hotkeys without composition:** `Ctrl+Alt+L` (Local Translate) and `Alt+Shift+Space` (temporary English) work when no Burmese composition is active (TSF `WantsKey` whitelist).
- Tray about line, **Diagnostics…**, csproj, TSF `.rc`, and installer `AppVersion` stay in sync at **0.7.1**.

## What's new in 0.7.0 — macOS 0.7.x parity line

Marketing version **0.7.0** (first Windows 0.7 line).

- **Learns your words** (Burmese + English): picks and typed words with a 30-day half-life and preceding-word context (`learned-words.json`), personal next-word pairs (`learned-bigrams.json`). Tray → *Learn My Words* / *Clear Learned Words…*.
- **Smarter suggestions** (ported from mboard-mac): conversational Burmese list with speech-ending ranking, updated `BurmeseWords.txt`, **myWord corpus frequency ranking** (`BurmeseWordFreq.txt`) so everyday words lead dictionary matches, Burmese/English trigram + next-word phrase maps, ranked work/engineering vocabulary.
- **English fixes**: common typos (`teh` → `the`), missing apostrophes (`dont` → `don't`), joined words (`seeyou` → `see you`) — shown as rows that replace the word (Tab).
- **Arithmetic**: type `12+7=` (or `၁၂+၇=`) → Tab appends `19`, or pick the second row to replace the expression.
- **Text replacements**: `%APPDATA%\MBoard\text-replacements.txt` (`shortcut<TAB>replacement`). Space expands, Backspace right after undoes.
- **Text shortcuts + engineering dictionary** (Mac parity): `%APPDATA%\MBoard\text-shortcuts.txt` and `engineering-dictionary.txt` (`trigger=expansion`). Exact shortcuts lead the suggestion popup; then learned words; then glossary (e.g. `chw` → CHWP / CHWS / CHWR). Tray toggles *Engineering Dictionary* and opens the files for edit. Shortcuts are never auto-expanded (use text replacements for Space expand).
- **Temporary English word** (Mac `mixedTyping` / ⌥⇧Space): while in Myanmar (`MM`), **`Alt+Shift+Space`** starts one English term without leaving MM; **Space** or **Return** (or Escape) ends it and returns to Myanmar typing. **`Shift+Space`** still toggles full MM ↔ EN. Tray → *Temporary English in Myanmar*. Note: Windows may use **Alt+Shift** alone for the system language switch; MBoard only consumes **Alt+Shift+Space** when its TIP is active. If that chord conflicts on your PC, turn off the legacy Alt+Shift language hotkey under Windows Settings → Time & language → Typing → Advanced keyboard settings → Input language hot keys.
- **Horizontal suggestion bar** + caret placement fallbacks (Excel / Chrome / Electron); never cover the line being typed.
- **AI Writing panel** (offline-first) — `Ctrl+Alt+R` opens Improve / Translate / Adjust Tone / Reply near the caret. Engines: bundled `Helpers\mboard-local-rewriter.exe` (llama.cpp) + downloaded Qwen 4B GGUF (~2.5 GB, SHA-checked) → Ollama if running → tray **Local Models** / “Set up Local Rewrite”. `LocalEditCheck` blocks results that change numbers, times, codes or weekdays (and warns on added words). **Cloud Gemini Rewrite** stays optional under tray → *Cloud AI Rewrite (Gemini)…* + Configure AI Key (not the default hotkey path). `Ctrl+Alt+Z` undoes the last insert.
- **Local Translate** (offline EN↔MM) — `Ctrl+Alt+L` after selecting text (also available as the Translate tab in AI Writing). Tray → **Local Models** downloads the ~424 MB MyanmarTranslator-210M-Pro (SHA-256 checked) into `%LOCALAPPDATA%\MBoard\LocalModels\`. Uses bundled `Helpers\mboard-local-translator.exe`; never calls cloud AI. Fact guards refuse inserts that change numbers, codes or weekdays.
- **✦ Auto Grammar** (opt-in, tray): after a 2 s pause the current sentence is corrected in place (`Ctrl+Alt+Z` undoes) or offered as a row (`"autoGrammarApply": "suggest"` in `rewrite-config.json`). Mid-word / open-bar / last-token / added-words gates (Mac 0.7.4). Rate-limited to 6/min.
- **Privacy / trust**: password-field disable, ACL lockdown for learned/config, API keys in Credential Manager, SHA-verified updater, `SECURITY.md` / `PRIVACY.md` / `THIRD_PARTY_NOTICES.md`.
- **Diagnostics…** (tray): shows marketing version + data/log paths (no keystrokes or secrets).
- Tray: toggles for all of the above, ✦ activity badge, *Check for Updates* (GitHub Releases).
- Every document change made on your behalf is **re-verified by the DLL** against the live text right before it happens; if the text changed, nothing is inserted.

## What's new in 0.6.0

Earlier Windows baseline before the 0.7.x parity line (learning, suggestions, arithmetic, text replacements, cloud Rewrite / Auto Grammar foundations). See git history / prior releases for detail.

## What's new in 0.5.0

- **Typing engine parity with macOS**: `BurmeseComposition` is now a direct port of `mboard-mac`, so conflicting marks replace each other (ိ → ီ, ု → ူ) and MyanSan shortcuts (စ + ျ → ဈ, သ + ြ → ဩ, ဩော် → ဪ) work.
- **Fixed: pressing Shift on its own committed the syllable** and broke stacking/kinzi (e.g. `i f F`). Modifier keys are now ignored by both the DLL and the engine.
- **Candidate popup at the text caret** (TSF `GetTextExt`, physical pixels, multi-monitor/DPI aware, flips above the line near the screen bottom) instead of at the mouse pointer.
- **Click a suggestion** in the popup to insert it.
- **English mode suggestions**: completions + next-word phrases (Tab to accept), learning words you type (`%APPDATA%\MBoard\learned-english.txt`).
- **Underlined composing text** (TSF display attribute provider).
- **Works in Store / UWP apps** (Start search, Settings, new Notepad …): immersive TIP category + AppContainer-accessible pipe.
- **Engine auto-start**: the DLL launches `MBoard.Server.exe` if it isn't running; the server is single-instance.
- **Robustness**: engine state is thread-safe (AI results can no longer race typing), several pipe listeners, a bad request can't kill the server, the DLL never deletes your text if the engine restarts, focus changes finish the composition in place.
- Tray icon shows **MM / EN**; left-click the tray icon to switch. Logs: `%APPDATA%\MBoard\server.log`.

## Credits & Attribution

- **Original MBoard Core**: Based on **[MBoard](https://github.com/eimg/mboard)** by **Ei Maung ([@eimg](https://github.com/eimg))** (MIT License).
- **macOS Sibling Project**: [Jeffreythaw/mboard-mac](https://github.com/Jeffreythaw/mboard-mac).
- **Burmese Word List**: ICU Burmese word-break dictionary (`resources/BurmeseWords-LICENSE.txt`).
- **Burmese Word Frequencies**: `resources/BurmeseWordFreq.txt` derived from [myWord](https://github.com/ye-kyaw-thu/myWord) by Ye Kyaw Thu (MIT; see `resources/BurmeseWordFreq-LICENSE.txt`).
- **Popup Font**: Masterpiece Yay Chan Zin (`resources/MasterpieceYayChanZin.ttf`).

## Download & Install (Windows 10/11 x64)

1. Download **`MBoard-Setup-v0.7.3-x64.exe`** from [Releases](https://github.com/Jeffreythaw/mboard-win/releases).
2. Double-click the installer (self-contained — no separate .NET Desktop Runtime install required). Setup automatically:
   - installs `MBoard.Server.exe`, `MBoardTSF.dll`, and the `Masterpiece Yay Chan Zin` Burmese font,
   - registers `MBoardTSF.dll` with Windows Text Services Framework (`regsvr32`),
   - optionally adds MBoard to Windows startup and launches the tray host.
3. Toggle Burmese (`MM`) ↔ English (`EN`) with **`Shift + Space`** (or left-click the tray icon). While in MM, **`Alt + Shift + Space`** types one temporary English word; Space or Return returns to Myanmar.
4. Suggestions: **Tab** accepts the first one, **↑ / ↓ + Enter** picks another, **Esc** closes the popup, or click a row.
5. *(Optional AI Suggestions)* Tray → **Configure AI Key…** to store up to 3 Gemini (or OpenAI-compatible) API keys in **Windows Credential Manager**. Provider/model settings stay in `%APPDATA%\MBoard\ai-config.json`. Keys are sent via `x-goog-api-key` with automatic rotation on HTTP `429` / quota limits. See [PRIVACY.md](PRIVACY.md).

## Build & Test on Windows 10/11

### 1. Run Core Unit Tests
```powershell
dotnet run --project tests/MBoard.Core.Tests
```

### 2. Build the C++ TSF DLL (x64)
```powershell
cmake -S src/MBoard.TSF -B build/tsf-x64 -A x64
cmake --build build/tsf-x64 --config Release
```

### 3. Build the C# Server & Tray Host
```powershell
dotnet publish src/MBoard.Server -c Release -r win-x64 --self-contained false -o build/server
```

### 4. Register TSF DLL (Run as Administrator) & Start Server
```powershell
regsvr32 build\tsf-x64\Release\MBoardTSF.dll
start build\server\MBoard.Server.exe
```

To unregister:
```powershell
regsvr32 /u build\tsf-x64\Release\MBoardTSF.dll
```

## License

MIT License — see [LICENSE](LICENSE).
