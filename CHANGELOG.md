# Changelog

## 0.7.3

- **AI Personal Learning (opt-in, off by default)** — port of mboard-mac `AIUserLearner`. Tray → *AI Personal Learning (opt-in)*. About once a day, after 20 new words, your most-used Burmese and English words and word pairs are sent to the AI you set up under *Configure AI Key…* (privacy-filtered first: no digits, emails, URLs, paths or quotes). The AI returns a short style hint, personal phrases and next-word continuations, saved owner-only in `%APPDATA%\MBoard\ai-learned-phrases.json`. They then show offline as ✦ rows in the suggestion bar, and the style hint is added to AI completion requests. *Refresh AI Style Profile Now* runs it on demand; *Clear Learned Words…* also deletes the profile. After a failed request MBoard waits an hour before trying again. Nothing is sent while the toggle is off.
- **Myanmar spelling corrections (optional, off by default)** — Mac `myCorrections`. Tray → *Myanmar Spelling Corrections*: common slips (`ကျနော်` → `ကျွန်တော်`, `မနက်ဖန်` → `မနက်ဖြန်`), a vowel sign typed twice, and asat + dot-below in the wrong order are offered as the first row (Tab replaces).
- **Auto calculation checked in Myanmar mode:** typing `၁+၁=` shows `၁+၁=၂` (Tab appends ၂) and `၂` (replaces the sum), same as the Mac. New tests cover it.
- Visible version **0.7.3**.


## 0.7.2

Mac parity: the typing features mboard-mac added in 0.6.x–0.7.4 that Windows was still missing.

- **English autocorrect as you type** (Mac "Auto-correct Spelling (English)", on by default). When you finish a word with Space, Enter or `. , ! ? ; : ) "`, MBoard fixes it on the spot, offline: the curated typo list (`teh` → the), unambiguous contractions (`dont` → don't, `im` → I'm), `i` → I, and the **Windows spelling dictionary** (Windows Spell Checking API, the one Edge and system text boxes use; at most 1 edit for words of 4 letters or fewer, 2 otherwise; single words only). Acronyms (HVAC), inner capitals (iPhone), chat shorthand (thx, pls, tmrw) and your learned words are left alone. **Backspace right after** restores what you typed, and MBoard stops correcting that word for the session. Skipped in password fields and in code editors (VS Code, Visual Studio, Cursor, JetBrains IDEs, Notepad++, Sublime, Windows Terminal). The word is replaced only if the app still shows exactly it before the caret. Tray: **Auto-correct Spelling (English)**.
- **Tap-to-correct.** When the word you are typing is misspelled (and is not the start of a real word), the suggestion bar shows the fix first (typo list, contraction, missed space such as `thankyou` → `thank you`, Windows spelling guess, adjacent-letter swaps first) and then your exact spelling in quotes. Tab takes the fix; picking the quoted word keeps it, stops autocorrect from changing it and learns it.
- **No suggestions, autocorrect or learning inside email addresses, URLs and paths** (`jeff@gmail.com`, `site.com/docs`, `my_name`), and no next-word guesses after them.
- **Suggestion bar no longer sticks.** It closes when you click anywhere outside it (in the text field, another window, a browser's autofill list) or switch apps, and late results (AI completions, Auto Grammar) cannot pop it back. An AI Writing / Translate panel stays open.
- **Auto Grammar tells you why it is quiet.** A greyed line under *✦ Auto Grammar* in the tray menu shows its status in the last app you typed in: off, not allowed here, needs an AI key, or the last check's result (fixed, no change needed, suggested, skipped for email/link, rate limit, AI request failed, not applied because the AI added words).
- Visible version **0.7.2** across `MBoard.Core.csproj`, `MBoard.Server.csproj`, `MBoardTSF.rc`, `installer/MBoardSetup.iss`, CI defaults and the tray. Existing settings are preserved (new `englishAutocorrect` key in `settings.json`, default on).

## 0.7.1

Patch release — replace the **0.7.0** installer.

- **Fix:** Installer PE `FileVersion` was `0.0.0.0` on `MBoard-Setup-v0.7.0-x64.exe` because Inno Setup defaults `VersionInfoVersion` to 0.0.0.0 unless set. `installer/MBoardSetup.iss` now sets `VersionInfoVersion` / `VersionInfoProductVersion` from `AppVersion`; CI asserts the built setup exe is not `0.0.0.*`. `MBoard.Core` assembly version aligned with the marketing line.
- **Fix:** TSF `WantsKey` now whitelists **`Ctrl+Alt+L`** (Local Translate) and **`Alt+Shift+Space`** (temporary English) when there is no active composition, so those hotkeys reach the server (issue #13).
- Visible version **0.7.1** kept in sync across `MBoard.Core.csproj`, `MBoard.Server.csproj`, `MBoardTSF.rc`, `installer/MBoardSetup.iss`, CI defaults, tray about line, and tray **Diagnostics…**.
- No Zawgyi→Unicode convert UI (out of scope). Existing settings are preserved.

## 0.7.0

First Windows **0.7.x** marketing line (parity hygiene after the typed-quality / trust / offline-AI stack).

- Visible version **0.7.0** kept in sync across `MBoard.Server.csproj`, `MBoardTSF.rc`, `installer/MBoardSetup.iss`, CI defaults, tray about line, and tray **Diagnostics…**.
- Parity features already on the stack tip (myWord ranking, shortcuts/engineering, temporary English, popup placement, Auto Grammar 0.7.4 gates, privacy hardening, signed updater SHA, Local Translate, AI Writing panel) ship under this version string.
- No Zawgyi→Unicode convert UI (out of scope). Existing settings are preserved.
- Known issue in the published v0.7.0 installer asset: Explorer Details **File version** showed `0.0.0.0` (fixed in **0.7.1**).
