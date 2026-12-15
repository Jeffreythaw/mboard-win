# MBoard for Windows privacy

MBoard is an input method. It sees what you type in the apps where you use it. This page describes what MBoard keeps, what leaves the PC, and how to remove it.

MBoard has no account, analytics or server of its own.

## Typing and suggestions

Burmese composition, dictionary suggestions, English completions, arithmetic and text shortcuts run on this PC.

To rank suggestions, MBoard keeps the words you pick and type, and pairs of consecutive words:

- `%APPDATA%\MBoard\learned-words.json`
- `%APPDATA%\MBoard\learned-bigrams.json`

These files, `ai-config.json`, `rewrite-config.json`, `settings.json`, and the whole `MBoard` folder are restricted so only your Windows user can read them. Files written by older versions are fixed when MBoard starts.

MBoard does **not** learn tokens that look like secrets or numbers (digits, API-key prefixes, password-near tokens, email/URL/path fragments).

Engineering dictionary entries and text shortcuts are plain files you edit. Do not put secrets in them.

To clear learned words, choose **Clear Learned Words…** in the tray menu.

## Where MBoard does not read your text

- **Password / secure fields:** when the focused control is a password box (Win32 `ES_PASSWORD`, WPF `PasswordBox`, or TSF password input scope), MBoard shows no suggestions, learns nothing, refuses AI features, and does not send document text over its local pipe.
- **Deny list:** AI Rewrite / Auto Grammar never run in password-manager apps listed in `rewrite-config.json` (`deniedApps`).

## Update checks

About 30 seconds after launch and then about once a day (when enabled), MBoard asks GitHub for this repository's latest release (`api.github.com`). GitHub receives normal request information. No typed text is sent.

You can turn this off with **Check for Updates** in the tray menu. When you choose **Download & Install**, MBoard downloads the installer and its `.sha256` checksum from this repository's GitHub Releases over HTTPS, verifies the digest (and Authenticode publisher when a signing cert pin is configured), and only then launches the installer. A checksum mismatch aborts without changing your install.

## Optional cloud AI (only after you add an API key)

These features are off until you enter a key via tray → **Configure AI Key…**. The provider is Gemini or an OpenAI-compatible endpoint you choose.

- **Non-secret settings** (provider, model, base URL, enabled flag) stay in `%APPDATA%\MBoard\ai-config.json`.
- **API keys** are stored in **Windows Credential Manager** (`MBoard/AI/ApiKeys`). Keys found in an older plaintext `ai-config.json` are migrated automatically and removed from the file.

| Feature | What is sent | When |
|---|---|---|
| AI Smart Suggestions (✦) | The word prefix you are typing and the previous word | While typing, when enabled. Never text with digits, `@`, `:`, `/`, `\` or secret-looking tokens. |
| Cloud AI Rewrite (optional tray path) | The selected text or paragraph, with digits, times and custom terms masked | Only when you use *Cloud AI Rewrite* after configuring a key — **not** the default `Ctrl+Alt+R` path. Refused in secure fields, denied apps, or with `@` / URLs / paths / card numbers / secret-looking tokens. |
| Auto Grammar | The sentence at the caret, masked the same way | After a pause in apps you allowed. Never while a word is still being typed or a non-grammar suggestion bar is open. |

The provider's own terms apply to anything sent. On a free Gemini key, Google may use submitted text to improve its products, and reviewers may read it.

## AI Writing panel (Ctrl+Alt+R)

Improve / Adjust Tone / Reply run on this PC only. Engines, in order: bundled `Helpers\mboard-local-rewriter.exe` (llama.cpp) with a downloaded Qwen 4B GGUF, then a running Ollama on `127.0.0.1:11434`. No cloud provider is used on this path. Translate in the panel uses Local Translate (below).

Download of Qwen 4B (~2.5 GB) starts only when you choose it in tray → **Local Models** or the panel’s “Download Qwen 4B” row:

- Model file is fetched over HTTPS from Hugging Face (`unsloth/Qwen3-4B-Instruct-2507-GGUF`, pinned revision).
- Size + SHA-256 are checked before use (fail closed on mismatch).
- Stored under `%LOCALAPPDATA%\MBoard\LocalModels\qwen3-4b-instruct-2507-q4km\`.

## Local Translate (Ctrl+Alt+L)

The selected text or current line is translated by the bundled `Helpers\mboard-local-translator.exe` helper and the MyanmarTranslator-210M-Pro model. Both run on this PC. The text and preview stay in memory and are not saved. No cloud provider is used on this path.

Download starts only when you choose it in tray → **Local Models**:

- Model files are fetched over HTTPS from Hugging Face (`freococo/MyanmarTranslator-210M-Pro`, pinned commit).
- Each file is checked against a pinned size and SHA-256 before use (fail closed on mismatch).
- Models are stored in `%LOCALAPPDATA%\MBoard\LocalModels\`. Remove them from **Local Models**, or delete that folder.

## Files

Under `%APPDATA%\MBoard\`:

| File | Contents |
|---|---|
| `learned-words.json`, `learned-bigrams.json` | Learned words and word pairs |
| `ai-config.json` | Cloud provider and model (no API keys after migration) |
| Windows Credential Manager `MBoard/AI/ApiKeys` | Cloud API key(s), if configured |
| `rewrite-config.json` | App permissions, deny list and custom mask terms |
| `settings.json` | Tray toggles (including Local Translate target) |
| `text-replacements.txt`, `text-shortcuts.txt`, `engineering-dictionary.txt` | User dictionaries / shortcuts |
| `server.log` | Diagnostics (no typed text) |

Under `%LOCALAPPDATA%\MBoard\LocalModels\` (optional download):

| Path | Contents |
|---|---|
| `myanmar-translator-210m-pro/` | SHA-verified MyanmarTranslator weights + tokenizer |
| `qwen3-4b-instruct-2507-q4km/` | SHA-verified Qwen 4B GGUF for AI Writing |

To remove everything:

1. Quit MBoard (tray → Exit).
2. Delete `%APPDATA%\MBoard\`.
3. Remove stored credentials named `MBoard/AI/ApiKeys` from Credential Manager if present.
4. Uninstall via the installer or unregister `MBoardTSF.dll`.
