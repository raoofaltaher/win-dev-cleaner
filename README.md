# Win Dev Cleaner

A small Windows app that removes the logins, tokens and API keys that browsers, terminals, command-line tools and apps leave behind, and frees space on your system drive. One file, no installation.

## Why I built it

Terminals, browsers and command-line tools quietly save my API keys and logins in files, and that is where malware looks first. My C: drive also kept filling up with caches I never see. I wanted one tool that fixes both.

## What it removes

It shows one list of everything it found on your PC. You select line by line what should be cleaned, and how much of it.

| | You can choose | Always kept |
|---|---|---|
| **Browsers** | only the cache, sign out, also the saved passwords, or everything | bookmarks, history, extensions |
| **Command history** | only the commands that contain a key, or all of them. PowerShell, Git Bash, Linux (WSL), VS Code and others | terminal settings |
| **AI tools** | only the prompts that contain a key, or all of them. Keys inside saved sessions and logs are covered with `****` | sessions and chats |
| **Command-line tools** | only the login, or also the API keys in their settings. About 110 tools, such as GitHub CLI, npm, Docker, AWS, Claude Code and Codex, also inside Linux (WSL) | their settings |
| **Apps** | the logins of VS Code, Cursor, Discord, Slack, Telegram, Steam, and of every app that is built like a browser | settings, chats, your files |
| **Windows** | every API key in a Windows variable, and logins in the Credential Manager | your Microsoft account |
| **Your own files** | `.env` files: only list them, or empty the keys. SSH keys: only those without a password, or all | everything else in these files |
| **Free space** | caches of uv, npm, NuGet, pip and other tools, temp files, Docker, the Recycle Bin | projects, running containers, Docker volumes |

Every browser, tool, app and variable has a line of its own, and only what is on your PC is shown. Programs it does not know are found as well, because it looks for what a key looks like. Afterwards it checks everything again and tells you what is left.

In saved sessions, logs and old copies of files it can only cover keys with a known shape, such as `ghp_...`. A key without a known shape stays readable there.

It never touches crypto wallets, password managers or your Microsoft account, because you could lose something for good.

## If you think malware was on your PC

Removing logins stops the next theft, not the last one: whoever copied a login can still use it. From another device, change your passwords (e-mail first), sign out of all sessions and replace your API keys. Then clean the PC with a virus scanner or reinstall Windows.

## How to use it

1. Download [**Win-Dev-Cleaner.exe**](https://github.com/raoofaltaher/win-dev-cleaner/releases/latest/download/Win-Dev-Cleaner.exe).
2. Double-click it and wait for the list. Nothing is selected at the start.
3. Move with `↑` `↓`, select a line with `Space`, and change how much of it is cleaned with `←` `→`. The right side explains every option.
4. Press `Enter` to start. Red means that something cannot be restored: then you have to type `DELETE` first.

It works on Windows 10 and 11. You do not need to install anything else.

To only see what it finds, without changing anything, run `Win-Dev-Cleaner.exe --list` in a terminal.

After a cleaning it saves a log on your PC: `%LOCALAPPDATA%\Win-Dev-Cleaner\log.txt`. The log says what was removed, but never contains your commands, keys or passwords, and it is not sent anywhere.

Is a tool missing? Every tool is a few lines in [programs.txt](src/programs.txt).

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
