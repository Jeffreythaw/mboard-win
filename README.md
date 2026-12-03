# MBoard for Windows (Hybrid TSF + .NET)

A native Windows 10/11 Burmese (Myanmar Unicode, **Pyidaungsu MM** on US QWERTY) & English Input Method built on **Option A — Hybrid Architecture**:

- **`src/MBoard.TSF/` (C++17 Windows Text Services Framework COM DLL)**: Thin, crash-safe in-process COM DLL (`MBoardTSF.dll`) implementing `ITfTextInputProcessorEx`, `ITfKeyEventSink`, `ITfCompositionSink`, and `ITfEditSession` for true marked-text composition in Microsoft Excel, Word, Chrome, Edge, and Thunderbird.
- **`src/MBoard.Core/` (C# .NET 8 Class Library)**: Cross-platform Pyidaungsu MM keymap (`VK_*`), Myanmar Unicode syllable composition (`BurmeseComposition`), 41k Burmese dictionary + English work/engineering suggestion engine (`SuggestionEngine`), and Named Pipe IPC protocol (`IpcProtocol`).
- **`src/MBoard.Server/` (C# .NET 8 Windows WPF/Tray Host)**: Named Pipe server (`\\.\pipe\MBoardWinEngine`), System Tray (`MM`/`EN`, `Shift+Space` toggle), and host for candidate popup & AI suggestions.
- **`tests/MBoard.Core.Tests/`**: 24 Pyidaungsu MM typing tests + Burmese/English suggestion tests ported from `mboard-mac`.

## Credits & Attribution

- **Original MBoard Core**: Based on **[MBoard](https://github.com/eimg/mboard)** by **Ei Maung ([@eimg](https://github.com/eimg))** (MIT License).
- **macOS Sibling Project**: [Jeffreythaw/mboard-mac](https://github.com/Jeffreythaw/mboard-mac).
- **Burmese Word List**: ICU Burmese word-break dictionary (`resources/BurmeseWords-LICENSE.txt`).
- **Popup Font**: Masterpiece Yay Chan Zin (`resources/MasterpieceYayChanZin.ttf`).

## Download & Install (Windows 10/11 x64)

1. Download **`MBoard-Setup-v0.4.0-x64.exe`** from [Releases](https://github.com/Jeffreythaw/mboard-win/releases).
2. Double-click the installer (self-contained — no separate .NET Desktop Runtime install required). Setup automatically:
   - installs `MBoard.Server.exe`, `MBoardTSF.dll`, and the `Masterpiece Yay Chan Zin` Burmese font,
   - registers `MBoardTSF.dll` with Windows Text Services Framework (`regsvr32`),
   - optionally adds MBoard to Windows startup and launches the tray host.
3. Toggle Burmese (`MM`) ↔ English (`EN`) with **`Shift + Space`**.
4. *(Optional AI Suggestions)* Edit `%APPDATA%\MBoard\ai-config.json` and add up to 3 Gemini API keys under `"apiKeys": ["KEY_1", "KEY_2", "KEY_3"]` (sent via `x-goog-api-key` header with automatic rotation on HTTP `429` / quota limits).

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
