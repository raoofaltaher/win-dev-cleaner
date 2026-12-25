# Win Dev Cleaner

A small Windows app that removes the logins, tokens and API keys that browsers, terminals, command-line tools and apps leave behind, and frees space on your system drive. One file, no installation.

## Why I built it

Terminals, browsers and command-line tools quietly save my API keys and logins in files, and that is where malware looks first. My C: drive also kept filling up with caches I never see. I wanted one tool that fixes both.

## What it removes

| | Removed | Kept |
|---|---|---|
| **Browsers** | logins, cookies, site data, old copies of your profile, login tokens in the history. Saved passwords only if you type `DELETE` | bookmarks, history, extensions |
| **Command-line tools** | logins and API keys of about 70 tools, such as GitHub CLI, npm, Docker, AWS, Vercel, Claude Code and Codex, also inside Linux (WSL) | their settings |
| **Apps and editors** | logins of VS Code, Cursor, Discord, Slack, and of every app that is built like a browser | settings, chats, your files |
| **Windows** | logins in the Credential Manager, API keys in user variables | your Microsoft account |
| **Terminals** | saved command history of PowerShell, Git Bash, Linux (WSL), VS Code and others | terminal settings |
| **AI tools** | prompts that contain a key. If you agree, keys inside saved sessions are covered with `****` | sessions and chats |
| **Caches** | uv, npm, npx, NuGet, pip, browsers, temp files older than 7 days | projects, packages in use |
| **Docker** | stopped containers, unused images, build cache | running containers, volumes |
| **Recycle Bin** | everything in it, if you agree | |

It also finds tools it does not know, because it looks for what a key looks like. Afterwards it checks everything again and tells you what is left.

It never touches SSH keys, crypto wallets, password managers or the files in your own projects, because you could lose something for good.

## If you think malware was on your PC

Removing logins stops the next theft, not the last one: whoever copied a login can still use it. From another device, change your passwords (e-mail first), sign out of all sessions and replace your API keys. Then clean the PC with a virus scanner or reinstall Windows.

## How to use it

1. Download [**Win-Dev-Cleaner.exe**](https://github.com/raoofaltaher/win-dev-cleaner/releases/latest/download/Win-Dev-Cleaner.exe).
2. Double-click it, choose what you want (1 = logins and keys, 2 = space, 3 = both) and answer the questions.

It works on Windows 10 and 11. You do not need to install anything else.

To only see what it finds, without changing anything, run `Win-Dev-Cleaner.exe --list` in a terminal.

After a cleaning it saves a log on your PC: `%LOCALAPPDATA%\Win-Dev-Cleaner\log.txt`. The log says what was removed, but never contains your commands, keys or passwords, and it is not sent anywhere.

Is a tool missing? Every tool is one line in [logins.txt](src/logins.txt).

## Windows may warn you

Windows warns about new apps that are not signed. It does not mean that it found a virus. Signing costs money every year, and this app is free. A virus scanner can also become suspicious, because the app opens the same places as malware does, but to empty them.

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
