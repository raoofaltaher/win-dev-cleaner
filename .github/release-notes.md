**New in 2.1.1: three fixes that the first real cleaning brought up.**

- A place was skipped without a word when Windows writes its name with other capitals than the app expected. This left the file with the Steam account name behind.
- The check at the end showed an error when a file had disappeared in the meantime.
- A value that a program had written with `\u002B` or `\u0022` in it was only emptied in part.
- New safety net: a settings file that was valid before is never left invalid. If emptying a key would damage it, the app leaves the file as it is and says so.

## What the app does

It looks at your PC and shows everything it found in one list. You select line by line what should be cleaned, and how much of it.

## How to use it

Download `Win-Dev-Cleaner.exe` and double-click it. You do not need to install anything.

- `↑` `↓` move from line to line.
- `Space` selects a line. Nothing is selected at the start.
- `←` `→` change how much of that line is cleaned. The right side explains every option.
- `Enter` shows your selection once more and starts. Red means that something cannot be restored: then you have to type `DELETE` first.
- `1` selects all logins and keys, `2` all free space, `N` nothing, `Esc` closes.

## What is in the list

| | You can choose |
|---|---|
| **Browsers** | only the cache, sign out, also the saved passwords, or everything. Every browser is found, also one from the Microsoft Store |
| **Command history** | only the commands that contain a key, or all of them. PowerShell, Git Bash, Linux (WSL), VS Code and others |
| **Prompts in AI tools** | only the prompts that contain a key, or all of them. Claude Code, Codex, Gemini CLI, OpenCode and others |
| **Saved AI sessions and logs** | keys inside are covered with `****`. Nothing is deleted |
| **Logins of command-line tools** | only the login, or also the API keys in the settings. About 110 tools, also inside Linux (WSL) |
| **Logins of apps** | VS Code, Cursor, Discord, Slack, Telegram, Steam, Signal, Thunderbird, and every app that is built like a browser |
| **Windows** | every API key in a Windows variable, and logins in the Credential Manager |
| **Your own files** | `.env` files: only list them, or empty the keys. SSH keys: only those without a password, or all |
| **Free space** | caches of uv, npm, npx, NuGet, pip, Bun, Yarn, pnpm, Deno, Go, Cargo, Gradle, Poetry, Conda, Composer, Electron, Scoop, editors and JetBrains, temp files, Docker and the Recycle Bin |

## Good to know

- Only what is on your PC is shown. Every browser, tool, app and variable has a line of its own.
- Programs the app does not know get a line as well, when their files contain something that looks like a key. These lines start at "only list them".
- If a selected line belongs to an open program, the app closes that program. It names these programs before it starts, so save your work first.
- After the cleaning it looks at everything again and tells you what is left.
- Bookmarks, browser history, extensions, AI sessions and chats, Docker volumes and the settings of your tools always stay.
- Crypto wallets, password managers and your Microsoft account are shown, but can never be selected.
- In saved sessions, logs and old copies of files, a key is recognised by its shape, such as `ghp_...`. A key without a known shape stays readable there. Replace such keys if you think that somebody has copied them.
- The lines for Telegram, Steam and Signal are new. Signal can only be signed out together with its messages on this PC, and Steam has to be closed first.
- `Win-Dev-Cleaner.exe --list` only shows what is found, without changing anything.
- A log is saved in `%LOCALAPPDATA%\Win-Dev-Cleaner\log.txt`. It never contains your commands, keys or passwords, and it is not sent anywhere.

## Windows may warn you

The app is new and not signed. [What to do, and how to check the file](https://github.com/raoofaltaher/win-dev-cleaner#windows-may-warn-you).

GitHub built and tested this file from the source code.
