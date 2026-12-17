# Reporting a security issue

Please report security problems privately. On GitHub, open this repository's **Security** tab and choose **Report a vulnerability**. If that option is not shown, open an issue that says only that you have a security report, and the maintainer will arrange a private channel. Do not post details publicly.

## In scope

- Typed text, learned words or clipboard contents leaking to a file, log, another app or the network.
- Text sent off the PC when the feature in use should stay local, or cloud features with no API key configured.
- Text read or sent while typing in a password / secure field, or in an app on the rewrite deny list (password managers).
- MBoard replacing or inserting text outside the selection or line it previewed.
- Update integrity: a download or update that installs without matching its published SHA-256 checksum, bypasses Authenticode publisher checks when a cert pin is configured (`MBOARD_UPDATE_PUBLISHER_THUMBPRINT`), or a way to make MBoard run a different helper binary.
- Local Translate or AI Writing (Qwen) model download that activates weights without matching the pinned size/SHA-256, or inserts a rewrite/translation that changes protected numbers / reference codes / weekdays without the LocalEditCheck block.
- Cloud Gemini Rewrite used when the user only invoked the local AI Writing path (`Ctrl+Alt+R`).
- API keys exposed outside Windows Credential Manager (for example left in plaintext `ai-config.json`).

## What to include

- MBoard version (tray tip / Diagnostics / installer, e.g. **0.7.3**), Windows version, and CPU architecture (x64).
- The host app and its version.
- Steps that reproduce the problem, using invented text.

Do not include real messages, passwords, API keys, or signing files.

Ordinary typing, suggestion or translation-quality problems can go in a normal issue.
