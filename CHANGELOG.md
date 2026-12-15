# Changelog

## Unreleased

- **Fix:** Installer PE `FileVersion` was `0.0.0.0` on `MBoard-Setup-v0.7.0-x64.exe` because Inno Setup defaults `VersionInfoVersion` to 0.0.0.0 unless set. `installer/MBoardSetup.iss` now sets `VersionInfoVersion` / `VersionInfoProductVersion` from `AppVersion`; CI asserts the built setup exe is not `0.0.0.*`. `MBoard.Core` assembly version aligned to **0.7.0**.

## 0.7.0

First Windows **0.7.x** marketing line (parity hygiene after the typed-quality / trust / offline-AI stack).

- Visible version **0.7.0** kept in sync across `MBoard.Server.csproj`, `MBoardTSF.rc`, `installer/MBoardSetup.iss`, CI defaults, tray about line, and tray **Diagnostics…**.
- Parity features already on the stack tip (myWord ranking, shortcuts/engineering, temporary English, popup placement, Auto Grammar 0.7.4 gates, privacy hardening, signed updater SHA, Local Translate, AI Writing panel) ship under this version string.
- No Zawgyi→Unicode convert UI (out of scope). Existing settings are preserved.
- Known issue in the published v0.7.0 installer asset: Explorer Details **File version** showed `0.0.0.0` (fixed in Unreleased).
