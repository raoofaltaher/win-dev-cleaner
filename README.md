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
| **Browsers** | cookies, logins and site data. Saved passwords only if you type `DELETE` | bookmarks, history, extensions |

It asks before it removes anything, and it skips whatever is not on your PC.

## How to use it

1. Download [**Win-Dev-Cleaner.exe**](https://github.com/raoofaltaher/win-dev-cleaner/releases/latest/download/Win-Dev-Cleaner.exe).
2. Double-click it and answer the questions.

It works on Windows 10 and 11. The file is not signed, so Windows may warn you: click **More info**, then **Run anyway**. PCs with Smart App Control turned on may block it.

To only see what it finds, without changing anything, run `Win-Dev-Cleaner.exe --list` in a terminal.

## License

[MIT](LICENSE)
