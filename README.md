# Win Dev Cleaner

A small Windows app that frees space on your system drive and removes the API keys and logins that terminals and browsers leave behind. One file, no installation.

## Why I built it

My C: drive kept filling up with caches I never see, and I learned that terminals quietly save API keys in their history. I wanted one tool that fixes both.

## What it removes

| | Removed | Kept |
|---|---|---|
| **uv** | unused downloads, or the whole cache if it is still over 20 GB | your projects and tools |
| **npm, npx** | unused downloads | your projects, packages in use |
| **NuGet, pip** | download caches | your projects |
| **Temp files** | files older than 7 days | newer files, files in use |
| **Docker** | stopped containers, unused images, build cache | running containers, volumes |
| **Terminals** | saved command history of PowerShell, Git Bash, Linux (WSL), VS Code, Cursor, Windows Terminal and others | your terminal settings |
| **AI tools** | saved prompts that look like they contain a key, or all prompts (Claude Code, Codex, OpenCode, Ollama, Docker AI) | sessions and chats |
| **Browsers** | caches. If you agree, also cookies, logins and site data. Saved passwords only if you type `DELETE` | bookmarks, history, extensions |
| **Recycle Bin** | everything in it, if you agree | |

It asks before it removes anything, and it skips whatever is not on your PC.

## How to use it

1. Download [**Win-Dev-Cleaner.exe**](https://github.com/raoofaltaher/win-dev-cleaner/releases/latest/download/Win-Dev-Cleaner.exe).
2. Double-click it and answer the questions.

It works on Windows 10 and 11. You do not need to install anything else.

To only see what it finds, without changing anything, run `Win-Dev-Cleaner.exe --list` in a terminal.

After a cleaning it saves a log on your PC: `%LOCALAPPDATA%\Win-Dev-Cleaner\log.txt`. The log says what was removed, but never contains your commands, keys or passwords, and it is not sent anywhere.

## Windows may warn you

Windows warns about new apps that are not signed. It does not mean that it found a virus. Signing costs money every year, and this app is free.

- **"Windows protected your PC"**: click **More info**, then **Run anyway**.
- **Smart App Control**: if it is turned on, it can block the app, and there is no button to allow it.

The app does not need administrator rights and has no code that connects to the internet. All its code is here, and GitHub builds the app from it.

To check that your file is the original, run this where you saved it. The result must be the same as the `sha256` code on the [release page](https://github.com/raoofaltaher/win-dev-cleaner/releases/latest).

```
certutil -hashfile Win-Dev-Cleaner.exe SHA256
```

If you have the [GitHub CLI](https://cli.github.com), this proves that GitHub built your file from this code:

```
gh attestation verify Win-Dev-Cleaner.exe --repo raoofaltaher/win-dev-cleaner
```

## License

[MIT](LICENSE). The icon is not part of it: "Geology" is [designed by Magnific from Flaticon](https://www.flaticon.com/free-icon/geology_9809633).
